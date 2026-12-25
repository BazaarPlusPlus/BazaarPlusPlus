using System.Buffers.Binary;
using BazaarPlusPlus.Storage.Paths;
using BazaarPlusPlus.Storage.RunLog;
using BazaarPlusPlus.Storage.RunLog.Replication;
using BazaarPlusPlus.Storage.Sqlite;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class QueuedRunLogLingerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private readonly RunLogStore _store;
    private readonly string _path;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(2);

    public QueuedRunLogLingerTests()
    {
        _path = PathConstants.RunLogDatabase(_root);
        _store = new RunLogStore(
            new TempDirPathProvider(_root),
            new SqliteOpenOptions(SqliteJournalMode.Delete)
        );
        _store.CreateRun(Request("first"));
    }

    private static RunLogCreateRequest Request(string id) =>
        new()
        {
            RunId = id,
            StartedAtUtc = DateTimeOffset.UtcNow,
            Hero = "Test",
            GameMode = "Ranked",
        };

    // In DELETE mode the database header change counter increments once per committed transaction.
    private int ChangeCounter()
    {
        using var file = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        file.Position = 24;
        Span<byte> counter = stackalloc byte[4];
        file.ReadExactly(counter);
        return BinaryPrimitives.ReadInt32BigEndian(counter);
    }

    [Fact]
    public async Task BurstCommitsOnceInFifoOrderAfterBoundedLinger()
    {
        using var queue = new QueuedRunLogStore(
            _store,
            batchLinger: TimeSpan.FromMilliseconds(400)
        );
        var before = ChangeCounter();
        queue.SaveCheckpoint("first", new() { LastSeq = 1 });
        await Task.Delay(40);
        Assert.Equal(before, ChangeCounter());
        queue.SaveCheckpoint("first", new() { LastSeq = 2 });
        Assert.True(SpinWait.SpinUntil(() => _store.TryResumeActiveRun()?.LastSeq == 2, Deadline));
        Assert.Equal(before + 1, ChangeCounter());
    }

    [Theory]
    [InlineData("create")]
    [InlineData("complete")]
    [InlineData("abandon")]
    [InlineData("attach")]
    [InlineData("flush")]
    [InlineData("dispose")]
    public async Task BoundaryInterruptsLingerAndSeesEarlierWrites(string boundary)
    {
        using var queue = new QueuedRunLogStore(_store, batchLinger: TimeSpan.FromSeconds(10));
        queue.SaveCheckpoint("first", new() { LastSeq = 7 });
        await Task.Delay(40);
        Assert.Equal(0, _store.TryResumeActiveRun()?.LastSeq);
        switch (boundary)
        {
            case "create":
                await Task.Run(() => queue.CreateRun(Request("second"))).WaitAsync(Deadline);
                break;
            case "complete":
                queue.CompleteRun("first", new() { EndedAtUtc = DateTimeOffset.UtcNow });
                Assert.True(
                    SpinWait.SpinUntil(() => _store.TryResumeActiveRun() == null, Deadline)
                );
                break;
            case "abandon":
                queue.MarkRunAbandoned("first", new() { EndedAtUtc = DateTimeOffset.UtcNow });
                Assert.True(
                    SpinWait.SpinUntil(() => _store.TryResumeActiveRun() == null, Deadline)
                );
                break;
            case "attach":
                var seen = new TaskCompletionSource<long?>(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
                queue.AttachBattle(
                    "first",
                    "battle",
                    (_, _) => seen.TrySetResult(_store.TryResumeActiveRun()?.LastSeq)
                );
                Assert.Equal(7, await seen.Task.WaitAsync(Deadline));
                break;
            case "flush":
                Assert.True(queue.TryFlushPendingWrites(Deadline));
                break;
            case "dispose":
                await Task.Run(queue.Dispose).WaitAsync(Deadline);
                break;
        }
        using var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT last_seq FROM runs WHERE run_id = 'first'";
        Assert.Equal(7L, command.ExecuteScalar());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, true);
    }
}
