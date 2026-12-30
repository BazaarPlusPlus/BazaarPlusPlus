#nullable enable
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.Game.BundlePipeline;
using BazaarPlusPlus.Game.Upload;
using BazaarPlusPlus.ModApi.Clients;
using BazaarPlusPlus.Storage.BundleQueue;
using Microsoft.Data.Sqlite;
using Xunit;

public sealed class UploadBackoffScenarios : IDisposable
{
    private const int Base = 180;

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "bpp-upload-backoff-scenarios-" + Guid.NewGuid().ToString("N")
    );

    public UploadBackoffScenarios() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task UploadAuthReusesOnlyFreshMatchingSessions()
    {
        string account = "104";
        using var h = new Harness(
            _root,
            ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"],
            Accepted,
            () => new(account, BppGameAuthSnapshot.ForSdk("game-token"))
        );
        await h.AttemptAsync();
        h.Advance(TimeSpan.FromSeconds(299));
        await h.AttemptAsync();
        h.Advance(TimeSpan.FromSeconds(1));
        await h.AttemptAsync();
        account = "207";
        await h.AttemptAsync();
        Assert.Equal(new[] { "104", "104", "207" }, h.Handler.Exchanges);
        Assert.Equal(
            new[]
            {
                "Bearer bppg1.1",
                "Bearer bppg1.1",
                "Bearer bppg1.1",
                "Bearer bppg1.1",
                "Bearer bppg1.1",
                "Bearer bppg1.1",
                "Bearer bppg1.2",
                "Bearer bppg1.2",
                "Bearer bppg1.2",
                "Bearer bppg1.3",
            },
            h.Handler.Bearers
        );
    }

    [Theory]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("mismatch")]
    public async Task UploadAuthFailureStillUploadsAndBacksOff(string failure)
    {
        using var h = new Harness(
            _root,
            ["a", "b", "c", "d", "e", "f", "g"],
            Accepted,
            () => new("781", BppGameAuthSnapshot.ForSdk("game-token"))
        );
        h.Handler.Failure = failure;
        await h.AttemptAsync();
        h.Handler.Failure = null;
        h.Advance(TimeSpan.FromSeconds(59));
        await h.AttemptAsync();
        Assert.Equal(6, h.Handler.Bearers.Count);
        Assert.All(h.Handler.Bearers, Assert.Null);
        Assert.Single(h.Handler.Exchanges);
        h.Advance(TimeSpan.FromSeconds(1));
        await h.AttemptAsync();
        Assert.Equal("Bearer bppg1.2", h.Handler.Bearers.Last());
    }

    [Theory]
    [InlineData(null, "valid")]
    [InlineData("  ", "valid")]
    [InlineData("00000000-0000-0000-0000-000000000000", "valid")]
    [InlineData("128", "  ")]
    public async Task UploadAuthMissingSkipsExchange(string? account, string token)
    {
        using var h = new Harness(
            _root,
            ["k"],
            Accepted,
            () => UploadAuthSnapshot.Create(account, BppGameAuthSnapshot.ForSdk(token))
        );
        await h.AttemptAsync();
        Assert.Empty(h.Handler.Exchanges);
        Assert.Null(Assert.Single(h.Handler.Bearers));
    }

    [Fact]
    public void UploadAuthReaderRunsOnlyOnStartingTick()
    {
        var reads = new List<int>();
        using var h = new Harness(
            _root,
            ["r"],
            Accepted,
            () =>
            {
                reads.Add(Environment.CurrentManagedThreadId);
                throw new InvalidOperationException();
            }
        );
        var runner = new StartupUploadAttemptRunner(
            new UploadFeedLogState(),
            h.Session.CaptureUploadAuth
        );
        var gate = new StartupUploadAttemptGate(7);
        void Tick(float now, bool live, bool defer) =>
            runner.Tick(gate, now, live, h.Session.RunAttemptAsync, CancellationToken.None, defer);
        Tick(4, false, false);
        Tick(8, true, false);
        Tick(9, false, true);
        Assert.Empty(reads);
        Tick(10, false, false);
        Assert.Equal(Environment.CurrentManagedThreadId, Assert.Single(reads));
        Assert.True(runner.TryDrainPendingTaskOnShutdown(TimeSpan.FromSeconds(5)));
        Assert.Null(Assert.Single(h.Handler.Bearers));
    }

    [Fact]
    public async Task LongAttemptStillWaitsAfterItsFailure()
    {
        var root = Path.Combine(_root, "long-attempt");
        int? retryAfter = null;
        using var harness = new Harness(root, ["a", "b", "c"], _ => Unavailable503(retryAfter));
        harness.RequestDuration = TimeSpan.FromSeconds(150);

        var startedAt = harness.Now;
        await harness.AttemptAsync();
        Check.That(harness.Now == startedAt.AddSeconds(150), "The clock moved during the request.");
        // The clock includes the slow request, so only 30 seconds have passed since failure.
        harness.Advance(TimeSpan.FromSeconds(Base - 150));
        harness.ExpectDeferred(await harness.AttemptAsync(), requests: 1, reads: 1);
        harness.Advance(TimeSpan.FromSeconds(150));
        await harness.AttemptAsync();
        Check.That(
            harness.Requests.Count == 2,
            "The window ends one base interval after the failure."
        );

        harness.Publish(new UploadArmRequested());
        retryAfter = 600;
        startedAt = harness.Now;
        await harness.AttemptAsync();
        harness.Now = startedAt.AddSeconds(700);
        harness.ExpectDeferred(await harness.AttemptAsync(), requests: 3, reads: 3);
        harness.Now = startedAt.AddSeconds(750);
        await harness.AttemptAsync();
        Check.That(harness.Requests.Count == 4, "Retry-After counts from the failure.");
    }

    [Fact]
    public async Task UnavailableEndpointBacksOffTheWholeQueue()
    {
        var root = Path.Combine(_root, "schedule");
        using var harness = new Harness(root, ["a", "b", "c"], _ => Unreachable());

        var first = await harness.AttemptAsync();
        Check.That(
            harness.Requests.SequenceEqual(["a"]) && harness.Reads == 1,
            "An unavailable endpoint must stop the batch after reading and sending one Bundle."
        );
        Check.That(
            first.Observations.Single().Kind == UploadAttemptObservationKind.Degraded,
            "The failed Bundle is reported once."
        );
        var a = harness.Row("a");
        Check.That(
            a.Status == "pending"
                && a.Attempts == 1
                && a.NextAttemptMs == harness.Now.ToUnixTimeMilliseconds()
                && a.LastErrorCode == "transport_error",
            "The failed row stays pending and due; the queue window holds the wait."
        );
        Check.That(
            harness.Row("b").Attempts == 0 && harness.Row("c").Attempts == 0,
            "The rest of the batch is not touched."
        );

        harness.Advance(TimeSpan.FromSeconds(100));
        harness.ExpectDeferred(await harness.AttemptAsync(), requests: 1, reads: 1);

        harness.Advance(TimeSpan.FromSeconds(Base - 100) - TimeSpan.FromMilliseconds(5));
        await harness.AttemptAsync();
        Check.That(
            harness.Requests.Count == 2 && harness.Requests[1] == "b",
            "The window ends at the base interval, and the least-attempted row goes first."
        );

        foreach (var window in new[] { 360, 720, 1440, 1800, 1800 })
            await harness.ExpectWindowAsync(window);
        Check.That(
            harness.Requests.SequenceEqual(["a", "b", "c", "a", "b", "c", "a"]),
            "One Bundle per window, rotating through the queue."
        );
    }

    [Fact]
    public async Task ExplicitArmEndsTheBackoff()
    {
        var root = Path.Combine(_root, "arm");
        using var harness = new Harness(root, ["a", "b", "c"], _ => Unavailable503());
        await harness.AttemptAsync();
        await harness.ExpectWindowAsync(Base);
        harness.Advance(TimeSpan.FromSeconds(10));
        harness.ExpectDeferred(await harness.AttemptAsync(), requests: 2, reads: 2);

        harness.Publish(new RunLifecycleChanged { IsInGameRun = true });
        harness.ExpectDeferred(await harness.AttemptAsync(), requests: 2, reads: 2);

        harness.Publish(new RunLifecycleChanged { IsInGameRun = false });
        await harness.AttemptAsync();
        Check.That(harness.Requests.Count == 3, "Leaving a run ends the backoff.");
        await harness.ExpectWindowAsync(Base);

        harness.Advance(TimeSpan.FromSeconds(10));
        harness.ExpectDeferred(await harness.AttemptAsync(), requests: 4, reads: 4);
        harness.Publish(new UploadArmRequested());
        await harness.AttemptAsync();
        Check.That(harness.Requests.Count == 5, "UploadArmRequested ends the backoff.");
    }

    [Fact]
    public async Task SuccessEndsTheBackoff()
    {
        var root = Path.Combine(_root, "success");
        using var harness = new Harness(
            root,
            ["a", "b", "c", "d"],
            bundleId => bundleId == "c" ? Accepted(bundleId) : Unavailable503()
        );
        await harness.AttemptAsync();
        await harness.ExpectWindowAsync(Base);
        await harness.ExpectWindowAsync(360);
        Check.That(
            harness.Requests.SequenceEqual(["a", "b", "c", "d"]),
            "The batch continues past a success."
        );
        Check.That(harness.Row("c").Status == "uploaded", "The accepted Bundle is committed.");
        await harness.ExpectWindowAsync(Base);
    }

    // A single Bundle can repeatedly get a service-wide 5xx. The rest of the queue still needs to drain.
    [Fact]
    public async Task OneFailingBundleDoesNotStarveTheQueue()
    {
        var root = Path.Combine(_root, "one-bad-bundle");
        using var harness = new Harness(
            root,
            ["a", "b", "c", "d", "e"],
            bundleId => bundleId == "a" ? Unavailable503() : Accepted(bundleId)
        );
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await harness.AttemptAsync();
            harness.Advance(TimeSpan.FromSeconds(Base));
        }
        foreach (var bundleId in new[] { "b", "c", "d", "e" })
            Check.That(
                harness.Row(bundleId).Status == "uploaded",
                $"Bundle {bundleId} must upload while another Bundle keeps failing."
            );
        Check.That(harness.Row("a").Status == "pending", "The failing Bundle stays pending.");
    }

    [Fact]
    public async Task RetryAfterFloorsTheWindowAndStaysOnTheRow()
    {
        var root = Path.Combine(_root, "retry-after");
        var retryAfter = 600;
        using var harness = new Harness(root, ["a", "b"], _ => Unavailable503(retryAfter));
        var openedAt = harness.Now;
        await harness.AttemptAsync();
        Check.That(
            harness.Row("a").NextAttemptMs == (openedAt.AddSeconds(600)).ToUnixTimeMilliseconds(),
            "The failed row carries the server's Retry-After."
        );
        harness.Advance(TimeSpan.FromSeconds(500));
        harness.ExpectDeferred(await harness.AttemptAsync(), requests: 1, reads: 1);
        harness.Advance(TimeSpan.FromSeconds(100));
        retryAfter = 7200;
        openedAt = harness.Now;
        await harness.AttemptAsync();
        Check.That(
            harness.Requests.SequenceEqual(["a", "b"]),
            "The Retry-After window ends on time."
        );
        Check.That(
            harness.Row("b").NextAttemptMs == openedAt.AddMinutes(30).ToUnixTimeMilliseconds(),
            "A Retry-After beyond the cap is clamped to 30 minutes on the row."
        );
        harness.Advance(TimeSpan.FromSeconds(1700));
        harness.ExpectDeferred(await harness.AttemptAsync(), requests: 2, reads: 2);
        harness.Advance(TimeSpan.FromSeconds(100));
        await harness.AttemptAsync();
        Check.That(harness.Requests.Count == 3, "The queue window is clamped to 30 minutes.");
    }

    [Fact]
    public async Task BundleFailureBacksOffOnlyItsRow()
    {
        var root = Path.Combine(_root, "bundle-failure");
        using var harness = new Harness(root, ["a", "b", "c"], _ => WrongReceipt());
        var first = harness.Now;
        await harness.AttemptAsync();
        Check.That(
            harness.Requests.SequenceEqual(["a", "b", "c"]),
            "A failure about one Bundle does not stop the batch."
        );
        foreach (var bundleId in new[] { "a", "b", "c" })
        {
            var row = harness.Row(bundleId);
            Check.That(
                row.Attempts == 1
                    && row.LastErrorCode == "invalid_success_receipt"
                    && row.NextAttemptMs == first.AddSeconds(Base).ToUnixTimeMilliseconds(),
                $"Bundle {bundleId} backs off by the base interval after its first failure."
            );
        }

        harness.Advance(TimeSpan.FromSeconds(1));
        var idle = await harness.AttemptAsync();
        Check.That(
            idle.Observations.Single().Kind == UploadAttemptObservationKind.NoWork,
            "Per-row backoff leaves no queue backoff: the next attempt just finds nothing due."
        );

        harness.Advance(TimeSpan.FromSeconds(Base - 1));
        var second = harness.Now;
        await harness.AttemptAsync();
        Check.That(
            harness.Requests.Count == 6
                && harness.Row("a").NextAttemptMs
                    == second.AddSeconds(2 * Base).ToUnixTimeMilliseconds(),
            "The row delay doubles with its recorded attempts."
        );
    }

    private static object Unreachable() => new HttpRequestException("network is unreachable");

    private static object Unavailable503(int? retryAfterSeconds = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        if (retryAfterSeconds is { } seconds)
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                TimeSpan.FromSeconds(seconds)
            );
        return response;
    }

    private static object Accepted(string bundleId) =>
        new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent(
                $"{{\"bundle_id\":\"{bundleId}\",\"run_id\":\"run-{bundleId}\",\"outcome\":\"stored\"}}",
                Encoding.UTF8,
                "application/json"
            ),
        };

    private static object WrongReceipt() =>
        new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent(
                "{\"bundle_id\":\"other\",\"run_id\":\"other\",\"outcome\":\"stored\"}",
                Encoding.UTF8,
                "application/json"
            ),
        };

    internal readonly record struct OutboxRow(
        string Status,
        int Attempts,
        long NextAttemptMs,
        string? LastErrorCode
    );

    // Use each Bundle ID as its file content so the fake server can identify the upload.
    private sealed class Harness : IDisposable
    {
        private readonly string _database;
        private readonly CountingFiles _files;
        private readonly ScriptedHandler _handler;
        private readonly TestServices _services;
        private readonly BundleUploadFeed.Session _session;
        private readonly IDisposable? _armSubscription;

        internal BundleUploadFeed.Session Session => _session;
        internal ScriptedHandler Handler => _handler;

        internal Harness(
            string root,
            string[] bundleIds,
            Func<string, object> answer,
            Func<UploadAuthSnapshot?>? readUploadAuth = null
        )
        {
            Directory.CreateDirectory(root);
            _database = Path.Combine(root, "queue.db");
            Now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var store = new BundleQueueStore(_database);
            var files = new Dictionary<string, byte[]>();
            using (var connection = new SqliteConnection($"Data Source={_database}"))
            {
                connection.Open();
                for (var index = 0; index < bundleIds.Length; index++)
                {
                    var bytes = Encoding.UTF8.GetBytes(bundleIds[index]);
                    files[bundleIds[index] + ".bundle"] = bytes;
                    using var command = connection.CreateCommand();
                    command.CommandText =
                        "INSERT INTO bundle_outbox (bundle_id, run_id, file_name, content_sha256_hex, content_digest, total_bytes, has_screenshot, sealed_at_ms, status, next_attempt_at_ms) VALUES ($bundleId, $runId, $fileName, $sha, 'digest', $length, 0, $sealedAt, 'pending', $sealedAt);";
                    command.Parameters.AddWithValue("$bundleId", bundleIds[index]);
                    command.Parameters.AddWithValue("$runId", "run-" + bundleIds[index]);
                    command.Parameters.AddWithValue("$fileName", bundleIds[index] + ".bundle");
                    command.Parameters.AddWithValue(
                        "$sha",
                        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
                    );
                    command.Parameters.AddWithValue("$length", bytes.Length);
                    command.Parameters.AddWithValue(
                        "$sealedAt",
                        Now.AddMinutes(index - bundleIds.Length).ToUnixTimeMilliseconds()
                    );
                    command.ExecuteNonQuery();
                }
            }
            _files = new CountingFiles(files);
            _handler = new ScriptedHandler(
                () => Now,
                bundleId =>
                {
                    Now += RequestDuration;
                    return answer(bundleId);
                }
            );
            _services = new TestServices(new TestPaths(root));
            _session = new BundleUploadFeed.Session(
                _services,
                Base,
                ModApiSession.TryCreate(
                    "https://example.test",
                    "test",
                    platformKey: null,
                    "BackoffTest",
                    TimeSpan.FromSeconds(5),
                    _handler
                ) ?? throw new InvalidOperationException("test Mod API session"),
                store,
                _files,
                () => Now,
                () => 0.5,
                readUploadAuth
            );
            _armSubscription = _session.SubscribeArmSignals();
        }

        internal DateTimeOffset Now { get; set; }

        internal TimeSpan RequestDuration { get; set; }
        internal IReadOnlyList<string> Requests => _handler.Requests;
        internal int Reads => _files.Reads;

        internal void Advance(TimeSpan by) => Now += by;

        internal void Publish<TEvent>(TEvent eventData)
            where TEvent : class => _services.EventBus.Publish(eventData);

        internal Task<UploadAttemptResult> AttemptAsync()
        {
            _session.CaptureUploadAuth();
            return _session.RunAttemptAsync(CancellationToken.None);
        }

        internal void ExpectDeferred(UploadAttemptResult result, int requests, int reads)
        {
            var observation = result.Observations.Single();
            Check.That(
                observation.Kind == UploadAttemptObservationKind.Deferred
                    && observation.ReasonCode == UploadLogReasonCode.QueueBackoff,
                "A backing-off session defers the attempt."
            );
            Check.That(
                Requests.Count == requests && Reads == reads,
                "A backing-off session reads, hashes and sends nothing."
            );
        }

        internal async Task ExpectWindowAsync(int seconds)
        {
            var requests = Requests.Count;
            var reads = Reads;
            var openedAt = Now;
            Now = openedAt.AddSeconds(seconds - 60);
            ExpectDeferred(await AttemptAsync(), requests, reads);
            Now = openedAt.AddSeconds(seconds);
            await AttemptAsync();
            Check.That(Requests.Count > requests, $"The {seconds} s window must end on time.");
        }

        internal OutboxRow Row(string bundleId)
        {
            using var connection = new SqliteConnection($"Data Source={_database}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT status, attempts, next_attempt_at_ms, last_error_code FROM bundle_outbox WHERE bundle_id = $bundleId;";
            command.Parameters.AddWithValue("$bundleId", bundleId);
            using var reader = command.ExecuteReader();
            Check.That(reader.Read(), $"Bundle {bundleId} has no outbox row.");
            return new OutboxRow(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)
            );
        }

        public void Dispose()
        {
            _armSubscription?.Dispose();
            _session.Dispose();
        }
    }

    private sealed class ScriptedHandler(Func<DateTimeOffset> clock, Func<string, object> answer)
        : HttpMessageHandler
    {
        internal List<string?> Bearers { get; } = new();
        internal List<string> Exchanges { get; } = new();
        internal string? Failure { get; set; }
        internal List<string> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            if (request.RequestUri!.AbsolutePath == "/ghost-battles/session")
            {
                using var json = System.Text.Json.JsonDocument.Parse(
                    await request.Content!.ReadAsStringAsync(cancellationToken)
                );
                var account = json.RootElement.GetProperty("game_account_id").GetString()!;
                Exchanges.Add(account);
                if (Failure == "http")
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                if (Failure == "timeout")
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        System.Text.Json.JsonSerializer.Serialize(
                            new
                            {
                                session_token = "bppg1." + Exchanges.Count,
                                account_id = Failure == "mismatch" ? "other" : account,
                                expires_at_ms = clock().AddMinutes(10).ToUnixTimeMilliseconds(),
                            }
                        ),
                        Encoding.UTF8,
                        "application/json"
                    ),
                };
            }
            Bearers.Add(request.Headers.Authorization?.ToString());
            var bundleId = Encoding.UTF8.GetString(
                await request.Content!.ReadAsByteArrayAsync(cancellationToken)
            );
            Requests.Add(bundleId);
            return answer(bundleId) switch
            {
                HttpResponseMessage response => response,
                Exception exception => throw exception,
                var other => throw new InvalidOperationException($"Unexpected answer {other}."),
            };
        }
    }

    private sealed class CountingFiles(Dictionary<string, byte[]> files) : IBundleOutboxFiles
    {
        internal int Reads { get; private set; }

        public Stream OpenRead(string fileName)
        {
            Reads++;
            return new MemoryStream(files[fileName], writable: false);
        }

        public bool Exists(string fileName) => files.ContainsKey(fileName);

        public long GetLength(string fileName) => files[fileName].Length;

        public void Delete(string fileName) => files.Remove(fileName);

        public IReadOnlyList<string> EnumerateBundleFileNames() => files.Keys.ToArray();
    }
}
