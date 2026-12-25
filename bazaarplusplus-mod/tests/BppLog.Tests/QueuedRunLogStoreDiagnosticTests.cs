#nullable enable
using BazaarPlusPlus.Storage.RunLog;
using BazaarPlusPlus.Storage.RunLog.Replication;
using Xunit;

namespace RunLoggingQueueLogging.Tests;

public sealed class QueuedRunLogStoreDiagnosticTests
{
    [Fact]
    public async Task Failed_append_emits_typed_write_diagnostic_without_description_text()
    {
        var failure = new InvalidOperationException("write failed");
        var logger = new CapturingRunLogStoreLogger();
        var inner = new DelegatingRunLogStore { Append = (_, _) => throw failure };
        var store = new QueuedRunLogStore(inner, TimeSpan.FromSeconds(1), logger);

        store.AppendEvent("run-123456789", new RunLogEvent());
        var diagnostic = await logger.Next.WaitAsync(TimeSpan.FromSeconds(2));
        store.Dispose();

        Assert.Equal(RunLogStoreDiagnosticKind.WriteFailed, diagnostic.Kind);
        Assert.Equal(RunLogStoreWriteOperation.AppendEvent, diagnostic.Operation);
        Assert.Equal("run-123456789", diagnostic.RunId);
        Assert.Same(failure, diagnostic.Exception);
        Assert.Null(diagnostic.TimeoutMilliseconds);
    }

    [Fact]
    public async Task Failed_account_write_emits_its_operation_and_run_id()
    {
        var failure = new InvalidOperationException("account write failed");
        var logger = new CapturingRunLogStoreLogger();
        var written = new List<(string RunId, string? AccountId)>();
        var inner = new DelegatingRunLogStore
        {
            SetAccount = (runId, accountId) =>
            {
                written.Add((runId, accountId));
                throw failure;
            },
        };
        var store = new QueuedRunLogStore(inner, TimeSpan.FromSeconds(1), logger);

        store.SetPlayerAccountIdOnce("run-blank", null);
        store.SetPlayerAccountIdOnce("run-blank", "   ");
        store.SetPlayerAccountIdOnce("run-account", "  account-1  ");
        var diagnostic = await logger.Next.WaitAsync(TimeSpan.FromSeconds(2));
        store.Dispose();

        Assert.Equal(RunLogStoreDiagnosticKind.WriteFailed, diagnostic.Kind);
        Assert.Equal(RunLogStoreWriteOperation.SetPlayerAccountId, diagnostic.Operation);
        Assert.Equal("run-account", diagnostic.RunId);
        Assert.Same(failure, diagnostic.Exception);
        Assert.Equal([("run-account", (string?)"account-1")], written);
        Assert.Single(logger.Diagnostics);
    }

    [Fact]
    public async Task Shutdown_timeout_emits_timeout_and_outstanding_write_count()
    {
        var attempts = 0;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var logger = new CapturingRunLogStoreLogger();
        var inner = new DelegatingRunLogStore
        {
            Append = (_, _) =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("write aborted after shutdown timeout");
            },
            Complete = _ =>
            {
                attempts++;
                throw new InvalidOperationException("no retries after timeout");
            },
        };
        var store = new QueuedRunLogStore(inner, TimeSpan.FromMilliseconds(25), logger);

        store.AppendEvent("run-1", new RunLogEvent());
        store.CompleteRun("run-1", new());
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
        store.Dispose();
        var diagnostic = await logger.Next.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(RunLogStoreDiagnosticKind.ShutdownDrainTimedOut, diagnostic.Kind);
        Assert.Equal(25, diagnostic.TimeoutMilliseconds);
        Assert.Equal(2, diagnostic.PendingCount);
        Assert.Null(diagnostic.RunId);
        Assert.Null(diagnostic.Exception);

        release.Set();
        await store.WorkerCompletion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, attempts);
        Assert.Single(logger.Diagnostics);
    }

    [Fact]
    public void Battle_and_terminal_writes_do_not_wait_for_a_blocked_append_and_publish_after_commit()
    {
        using var release = new ManualResetEventSlim();
        var writes = new List<string>();
        using var store = new QueuedRunLogStore(
            new DelegatingRunLogStore
            {
                Append = (_, _) =>
                {
                    release.Wait(TimeSpan.FromSeconds(5));
                    writes.Add("append");
                },
                Complete = _ => writes.Add("commit"),
            }
        );
        store.RunCompleted += id => writes.Add(id);
        store.AppendEvent("run", new());
        store.AttachBattle("run", "battle", (battle, _) => writes.Add(battle));
        store.CompleteRun("run", new() { Status = "completed" });
        Assert.Empty(writes);
        release.Set();
        Assert.True(store.TryFlushPendingWrites(TimeSpan.FromSeconds(2)));
        Assert.Equal(["append", "battle", "commit", "run"], writes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Lifecycle_writes_retry_in_order_and_publish_once_after_success(int failures)
    {
        var attempts = new Dictionary<string, int>();
        var writes = new List<string>();
        var status = "active";
        void Write(string operation)
        {
            attempts[operation] = attempts.GetValueOrDefault(operation) + 1;
            if (attempts[operation] <= failures)
                throw new Microsoft.Data.Sqlite.SqliteException("SQLITE_BUSY", 5);
            writes.Add(operation);
        }

        var logger = new CapturingRunLogStoreLogger();
        using var store = new QueuedRunLogStore(
            new DelegatingRunLogStore
            {
                Complete = completion =>
                {
                    Write("commit");
                    status = completion.Status;
                },
                Abandon = abandonment => Write(abandonment.Status),
            },
            logger
        );
        store.RunCompleted += id => writes.Add($"{id}:{status}");
        store.AttachBattle("run", "battle", (battle, _) => Write(battle));
        store.CompleteRun("run", new());
        store.MarkRunAbandoned("other", new());

        Assert.True(store.TryFlushPendingWrites(TimeSpan.FromSeconds(3)));
        Assert.Equal(["battle", "commit", "run:completed", "abandoned"], writes);
        Assert.All(attempts.Values, count => Assert.Equal(failures + 1, count));
        Assert.Empty(logger.Diagnostics);
    }

    [Fact]
    public void Persistent_failure_stops_after_three_attempts_without_publishing()
    {
        var attempts = 0;
        var published = false;
        var logger = new CapturingRunLogStoreLogger();
        using var store = new QueuedRunLogStore(
            new DelegatingRunLogStore
            {
                Complete = _ =>
                {
                    attempts++;
                    throw new InvalidOperationException();
                },
            },
            logger
        );
        store.RunCompleted += _ => published = true;
        store.CompleteRun("run", new());
        Assert.True(store.TryFlushPendingWrites(TimeSpan.FromSeconds(2)));
        Assert.Equal(3, attempts);
        Assert.False(published);
        Assert.Equal(
            RunLogStoreWriteOperation.CompleteRun,
            Assert.Single(logger.Diagnostics).Operation
        );
    }

    private sealed class CapturingRunLogStoreLogger : IRunLogStoreLogger
    {
        private readonly List<RunLogStoreDiagnostic> _diagnostics = new();
        private readonly TaskCompletionSource<RunLogStoreDiagnostic> _next = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        internal Task<RunLogStoreDiagnostic> Next => _next.Task;
        internal IReadOnlyList<RunLogStoreDiagnostic> Diagnostics
        {
            get
            {
                lock (_diagnostics)
                    return _diagnostics.ToArray();
            }
        }

        public void Emit(RunLogStoreDiagnostic diagnostic)
        {
            lock (_diagnostics)
                _diagnostics.Add(diagnostic);
            _next.TrySetResult(diagnostic);
        }
    }

    private sealed class DelegatingRunLogStore : IRunLogStore
    {
        internal Action<string, RunLogEvent>? Append { get; init; }

        internal Action<string, string?>? SetAccount { get; init; }

        public RunLogSessionState? TryResumeActiveRun() => null;

        public RunLogSessionState CreateRun(RunLogCreateRequest request) => new();

        public void SetPlayerAccountIdOnce(string runId, string? playerAccountId) =>
            SetAccount?.Invoke(runId, playerAccountId);

        public void AppendEvent(string runId, RunLogEvent entry) => Append?.Invoke(runId, entry);

        public void SaveCheckpoint(string runId, RunLogCheckpoint checkpoint) { }

        internal Action<RunLogCompletion>? Complete { get; init; }

        public void CompleteRun(string runId, RunLogCompletion completion) =>
            Complete?.Invoke(completion);

        internal Action<RunLogAbandonment>? Abandon { get; init; }

        public void MarkRunAbandoned(string runId, RunLogAbandonment abandonment) =>
            Abandon?.Invoke(abandonment);
    }
}
