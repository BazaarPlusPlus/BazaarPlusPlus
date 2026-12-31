#nullable enable
using System.Security.Cryptography;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Game.Upload;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.ModApi;
using BazaarPlusPlus.ModApi.Clients;
using BazaarPlusPlus.Storage.BundleQueue;
using BazaarPlusPlus.Storage.Paths;
using BazaarPlusPlus.Storage.Sqlite;

namespace BazaarPlusPlus.Game.BundlePipeline;

public static class BundleUploadFeed
{
    public const int MaximumAttemptBatch = 3;

    public static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromMinutes(30);

    // Cover the first retry's maximum positive jitter so it can run on the next pump tick.
    private const double WindowEndSlackFraction = 0.15;

    public static Session Activate(
        IBppServices services,
        UploadPumpCadence cadence,
        string? platformKey,
        SqliteOpenOptions databaseOptions,
        Func<UploadAuthSnapshot?>? readUploadAuth = null,
        Func<string?>? readEnvironmentIntegrityHeader = null,
        IClientAttestationSigner? attestationSigner = null
    ) =>
        new(
            services,
            cadence,
            platformKey,
            databaseOptions,
            readUploadAuth,
            readEnvironmentIntegrityHeader,
            attestationSigner
        );

    /// <summary>jitterSample is a uniform sample in [0, 1).</summary>
    public static TimeSpan RetryDelay(
        int baseSeconds,
        int priorFailures,
        double jitterSample,
        int? retryAfterSeconds
    )
    {
        var exponent = Math.Min(Math.Max(priorFailures, 0), 30);
        var sample = double.IsNaN(jitterSample) ? 0.5d : Math.Min(Math.Max(jitterSample, 0d), 1d);
        var factor = 1d + 0.2d * (sample - 0.5d);
        var backoff = Math.Max(baseSeconds, 0) * Math.Pow(2, exponent) * factor;
        var seconds = Math.Max(backoff, Math.Max(retryAfterSeconds ?? 0, 0));
        return TimeSpan.FromSeconds(Math.Min(seconds, MaximumRetryDelay.TotalSeconds));
    }

    public sealed class Session : IDisposable
    {
        private static readonly TimeSpan PendingRetention = TimeSpan.FromDays(14);
        private static readonly TimeSpan PermanentFileRetention = TimeSpan.FromDays(7);
        private const long SoftLimitBytes = 512L * 1024 * 1024;
        private readonly IBppServices _services;
        private readonly ModApiSession _modApiSession;
        private readonly BundleQueueStore _queueStore;
        private readonly IBundleOutboxFiles _files;
        private readonly int _retryIntervalSeconds;
        private readonly Func<DateTimeOffset> _utcNow;
        private readonly Func<double> _jitterSample;

        private readonly Func<string?>? _readEnvironmentIntegrityHeader;
        private readonly Func<UploadAuthSnapshot?>? _readUploadAuth;
        private readonly UploadGhostSessionCache _cache = new();
        private UploadAuthSnapshot? _snapshot;

        // Only the active attempt owns the backoff state. Other threads set _backoffClearRequested.
        private int _consecutiveEndpointFailures;
        private DateTimeOffset? _queueBackoffUntil;
        private int _backoffClearRequested;

        public Session(
            IBppServices services,
            UploadPumpCadence cadence,
            string? platformKey,
            SqliteOpenOptions databaseOptions,
            Func<UploadAuthSnapshot?>? readUploadAuth = null,
            Func<string?>? readEnvironmentIntegrityHeader = null,
            IClientAttestationSigner? attestationSigner = null
        )
        {
            _readUploadAuth = readUploadAuth;
            _readEnvironmentIntegrityHeader = readEnvironmentIntegrityHeader;
            _services = services;
            var root = services.Paths.RequireDataRoot();
            _queueStore = new BundleQueueStore(PathConstants.RunLogDatabase(root), databaseOptions);
            _files = new SystemBundleOutboxFiles(PathConstants.BundleOutbox(root));
            _modApiSession =
                ModApiSession.TryCreate(
                    ModApiUploadDefaults.ApiBaseUrl,
                    BppPluginVersion.Current,
                    platformKey,
                    "BundleUpload",
                    TimeSpan.FromSeconds(ModApiUploadDefaults.RequestTimeoutSeconds),
                    attestationSigner: attestationSigner
                ) ?? throw new InvalidOperationException("Mod API route is invalid.");
            _retryIntervalSeconds = cadence.RetryIntervalSeconds;
            _utcNow = static () => DateTimeOffset.UtcNow;
            _jitterSample = new Random().NextDouble;
        }

        public Session(
            IBppServices services,
            int retryIntervalSeconds,
            ModApiSession modApiSession,
            BundleQueueStore queueStore,
            IBundleOutboxFiles files,
            Func<DateTimeOffset>? utcNow = null,
            Func<double>? jitterSample = null,
            Func<UploadAuthSnapshot?>? readUploadAuth = null,
            Func<string?>? readEnvironmentIntegrityHeader = null
        )
        {
            _readUploadAuth = readUploadAuth;
            _readEnvironmentIntegrityHeader = readEnvironmentIntegrityHeader;
            _services = services ?? throw new ArgumentNullException(nameof(services));
            _retryIntervalSeconds = retryIntervalSeconds;
            _modApiSession =
                modApiSession ?? throw new ArgumentNullException(nameof(modApiSession));
            _queueStore = queueStore ?? throw new ArgumentNullException(nameof(queueStore));
            _files = files ?? throw new ArgumentNullException(nameof(files));
            _utcNow = utcNow ?? (static () => DateTimeOffset.UtcNow);
            _jitterSample = jitterSample ?? new Random().NextDouble;
        }

        // The runner serializes attempts. Hand off only managed values to the worker.
        public void CaptureUploadAuth()
        {
            try
            {
                _snapshot = _readUploadAuth?.Invoke();
            }
            catch
            {
                _snapshot = null;
            }
        }

        private string? ReadEnvironmentIntegrityHeader()
        {
            try
            {
                return _readEnvironmentIntegrityHeader?.Invoke();
            }
            catch (Exception)
            {
                // Shadow telemetry must never prevent an upload.
                return null;
            }
        }

        private async Task<string?> BearerAsync(UploadAuthSnapshot? snapshot, CancellationToken ct)
        {
            var account = snapshot?.AccountId?.Trim();
            var auth = snapshot?.Auth;
            if (
                string.IsNullOrWhiteSpace(account)
                || (Guid.TryParse(account, out var id) && id == Guid.Empty)
                || auth == null
                || string.IsNullOrWhiteSpace(auth.AccessToken)
            )
                return null;
            if (!_cache.ShouldExchange(account, _utcNow().ToUnixTimeMilliseconds(), out var token))
                return token;
            try
            {
                var result = await _modApiSession
                    .CreateGhostSessionAsync(
                        auth.AccessToken,
                        account,
                        auth.Platform,
                        auth.Flavor,
                        ct,
                        auth.IsSdk ? "sdk" : null,
                        sessionRequestTimeout: TimeSpan.FromSeconds(2)
                    )
                    .ConfigureAwait(false);
                if (
                    result.Succeeded
                    && result.AccountId == account
                    && result.SessionToken is { } bearer
                    && bearer.StartsWith("bppg1.", StringComparison.Ordinal)
                    && result.ExpiresAtUtc > _utcNow()
                )
                {
                    _cache.Store(account, bearer, result.ExpiresAtUtc.ToUnixTimeMilliseconds());
                    return bearer;
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }
            _cache.Fail(account, _utcNow().ToUnixTimeMilliseconds());
            return null;
        }

        public async Task<UploadAttemptResult> RunAttemptAsync(CancellationToken cancellationToken)
        {
            var snapshot = Interlocked.Exchange(ref _snapshot, null);
            _cache.ObserveAccount(snapshot?.AccountId?.Trim());
            var startedAt = _utcNow();
            if (Interlocked.Exchange(ref _backoffClearRequested, 0) == 1)
                EndQueueBackoff();
            Cleanup(startedAt);
            if (IsQueueBackingOff(startedAt))
                return UploadAttemptResult.From(
                    UploadAttemptObservation.Deferred(UploadLogReasonCode.QueueBackoff)
                );
            var rows = _queueStore.ListDue(startedAt, MaximumAttemptBatch);
            if (rows.Count == 0)
                return UploadAttemptResult.NoWork();
            var observations = new List<UploadAttemptObservation>();
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var stream = _files.OpenRead(row.FileName);
                    if (stream.Length != row.TotalBytes)
                        throw new InvalidDataException("bundle_length_mismatch");
                    string digest;
                    using (var sha256 = SHA256.Create())
                        digest = BitConverter
                            .ToString(sha256.ComputeHash(stream))
                            .Replace("-", string.Empty)
                            .ToLowerInvariant();
                    if (!string.Equals(digest, row.ContentSha256Hex, StringComparison.Ordinal))
                        throw new InvalidDataException("bundle_digest_mismatch");
                    stream.Seek(0, SeekOrigin.Begin);
                    var response = await _modApiSession
                        .UploadBundleAsync(
                            stream,
                            row.TotalBytes,
                            row.ContentDigest,
                            row.BundleId,
                            row.RunId,
                            cancellationToken,
                            authorizationBearer: await BearerAsync(snapshot, cancellationToken)
                                .ConfigureAwait(false),
                            environmentIntegrityHeader: ReadEnvironmentIntegrityHeader()
                        )
                        .ConfigureAwait(false);
                    ApplyResponse(row, response);
                    switch (response.Disposition)
                    {
                        case BundleUploadDisposition.Uploaded:
                        case BundleUploadDisposition.Equivalent:
                            // The upload is committed; a file delete that throws below must not
                            // keep the queue backing off.
                            EndQueueBackoff();
                            _files.Delete(row.FileName);
                            BundlePipelineLog.Info(
                                new BppLogEvent(
                                    BppLogFeatureScope.BundlePipeline,
                                    "bundle_pipeline.upload.succeeded"
                                ),
                                row.RunId,
                                row.BundleId
                            );
                            observations.Add(UploadAttemptObservation.Succeeded(row.RunId));
                            break;
                        case BundleUploadDisposition.Transient:
                            LogUploadDegraded(row, response);
                            observations.Add(
                                UploadAttemptObservation.Degraded(
                                    row.RunId,
                                    UploadLogReasonCode.RemoteUploadFailed,
                                    response.DiagnosticException
                                )
                            );
                            break;
                        case BundleUploadDisposition.EndpointUnavailable:
                            LogUploadDegraded(row, response);
                            observations.Add(
                                UploadAttemptObservation.Degraded(
                                    row.RunId,
                                    UploadLogReasonCode.RemoteUploadFailed,
                                    response.DiagnosticException
                                )
                            );
                            // An endpoint outage would fail every remaining Bundle in the batch.
                            OpenQueueBackoff(startedAt, response);
                            return UploadAttemptResult.From(observations);
                        case BundleUploadDisposition.Permanent:
                            LogUploadDegraded(row, response);
                            observations.Add(
                                UploadAttemptObservation.Degraded(
                                    row.RunId,
                                    UploadLogReasonCode.PayloadInvalid,
                                    response.DiagnosticException
                                )
                            );
                            break;
                        default:
                            throw UnhandledDisposition(response.Disposition);
                    }
                }
                catch (FileNotFoundException)
                {
                    ScheduleReseal(row, "pending_file_missing");
                    BundlePipelineLog.Warn(
                        new BppLogEvent(
                            BppLogFeatureScope.BundlePipeline,
                            "bundle_pipeline.upload.degraded",
                            storm: ["category"]
                        ),
                        "pending_file_missing",
                        runId: row.RunId
                    );
                    observations.Add(
                        UploadAttemptObservation.Degraded(
                            row.RunId,
                            UploadLogReasonCode.PayloadUnreadable
                        )
                    );
                }
                catch (InvalidDataException ex)
                {
                    ScheduleReseal(row, ex.Message);
                    BundlePipelineLog.Warn(
                        new BppLogEvent(
                            BppLogFeatureScope.BundlePipeline,
                            "bundle_pipeline.upload.degraded",
                            storm: ["category"]
                        ),
                        ex.Message,
                        ex,
                        row.RunId
                    );
                    observations.Add(
                        UploadAttemptObservation.Degraded(
                            row.RunId,
                            UploadLogReasonCode.PayloadInvalid,
                            ex
                        )
                    );
                }
                catch (IOException ex)
                {
                    RecordTransient(row, "file_io_error", ex.Message, RowRetryDelay(row, null));
                    BundlePipelineLog.Warn(
                        new BppLogEvent(
                            BppLogFeatureScope.BundlePipeline,
                            "bundle_pipeline.upload.degraded",
                            storm: ["category"]
                        ),
                        "file_io_error",
                        ex,
                        row.RunId
                    );
                    observations.Add(
                        UploadAttemptObservation.Degraded(
                            row.RunId,
                            UploadLogReasonCode.PayloadUnreadable,
                            ex
                        )
                    );
                }
            }
            return UploadAttemptResult.From(observations);
        }

        private void ScheduleReseal(BundleOutboxRecord row, string reason)
        {
            if (_queueStore.FailOutboxAndScheduleReseal(row.BundleId, row.RunId, reason, _utcNow()))
                _services.EventBus.Publish(new BundleSealJobRecreated { RunId = row.RunId });
        }

        /// <summary>The bus invokes subscribers in order, so this handler must be installed before the pump's arm handler.
        /// The pump releases this subscription before draining the active attempt.</summary>
        public IDisposable SubscribeArmSignals() =>
            new ArmSubscriptions(
                _services.EventBus.Subscribe<UploadArmRequested>(_ => RequestBackoffClear()),
                _services.EventBus.Subscribe<RunLifecycleChanged>(change =>
                {
                    if (change != null && !change.IsInGameRun)
                        RequestBackoffClear();
                })
            );

        public void Dispose() => _modApiSession.Dispose();

        // Set from the event bus on any thread; the next attempt consumes it at its start, so an
        // arm that lands during an in-flight attempt is not undone by that attempt's failure.
        private void RequestBackoffClear() => Interlocked.Exchange(ref _backoffClearRequested, 1);

        private void EndQueueBackoff()
        {
            _consecutiveEndpointFailures = 0;
            _queueBackoffUntil = null;
        }

        // Anchor the window at attempt start to align with the pump tick, but allow a full delay after a slow attempt fails.
        private void OpenQueueBackoff(DateTimeOffset startedAt, BundleUploadResponse response)
        {
            var delay = RetryDelay(
                _retryIntervalSeconds,
                _consecutiveEndpointFailures,
                _jitterSample(),
                response.RetryAfterSeconds
            );
            var minimumQuiet = RetryDelay(
                _retryIntervalSeconds,
                0,
                0.5d,
                response.RetryAfterSeconds
            );
            var fromStart = startedAt + delay;
            var fromFailure = _utcNow() + minimumQuiet;
            _consecutiveEndpointFailures++;
            _queueBackoffUntil = fromStart > fromFailure ? fromStart : fromFailure;
            BppLog.InfoEvent(
                new BppLogEvent(
                    BppLogFeatureScope.BundlePipeline,
                    "bundle_pipeline.upload.backoff_opened"
                ),
                ("category", response.Code),
                ("consecutive_failures", _consecutiveEndpointFailures),
                ("delay_seconds", (long)Math.Round(delay.TotalSeconds))
            );
        }

        // A window longer than the cap means the wall clock moved backwards.
        private bool IsQueueBackingOff(DateTimeOffset now)
        {
            if (_queueBackoffUntil is not { } until)
                return false;
            var remaining = until - now;
            if (
                remaining.TotalSeconds >= _retryIntervalSeconds * WindowEndSlackFraction
                && remaining <= MaximumRetryDelay
            )
                return true;
            _queueBackoffUntil = null;
            return false;
        }

        private static void LogUploadDegraded(
            BundleOutboxRecord row,
            BundleUploadResponse response
        ) =>
            BundlePipelineLog.Warn(
                new BppLogEvent(
                    BppLogFeatureScope.BundlePipeline,
                    "bundle_pipeline.upload.degraded",
                    storm: ["category"]
                ),
                response.Code,
                response.DiagnosticException,
                runId: row.RunId
            );

        private static InvalidOperationException UnhandledDisposition(
            BundleUploadDisposition disposition
        ) => new($"Unhandled Bundle upload disposition '{disposition}'.");

        private void ApplyResponse(BundleOutboxRecord row, BundleUploadResponse response)
        {
            switch (response.Disposition)
            {
                case BundleUploadDisposition.Uploaded:
                case BundleUploadDisposition.Equivalent:
                case BundleUploadDisposition.Permanent:
                    _queueStore.RecordOutcome(
                        row.BundleId,
                        new BundleUploadOutcomeRecord(
                            response.Disposition != BundleUploadDisposition.Permanent,
                            response.Code,
                            response.Detail,
                            response.RequestId,
                            response.Outcome
                        ),
                        _utcNow()
                    );
                    return;
                case BundleUploadDisposition.Transient:
                    RecordTransient(
                        row,
                        response.Code,
                        response.Detail,
                        RowRetryDelay(row, response.RetryAfterSeconds)
                    );
                    return;
                case BundleUploadDisposition.EndpointUnavailable:
                    // The queue backoff owns the wait; the row keeps only the server's own
                    // Retry-After, so a restart or an arm retries it at once.
                    RecordTransient(
                        row,
                        response.Code,
                        response.Detail,
                        RetryDelay(0, 0, 0d, response.RetryAfterSeconds)
                    );
                    return;
                default:
                    throw UnhandledDisposition(response.Disposition);
            }
        }

        private TimeSpan RowRetryDelay(BundleOutboxRecord row, int? retryAfterSeconds) =>
            RetryDelay(_retryIntervalSeconds, row.Attempts, _jitterSample(), retryAfterSeconds);

        private void RecordTransient(
            BundleOutboxRecord row,
            string code,
            string? detail,
            TimeSpan delay
        )
        {
            var now = _utcNow();
            _queueStore.RecordTransient(row.BundleId, code, detail, now, now + delay);
        }

        private void Cleanup(DateTimeOffset now)
        {
            _queueStore.ExpirePending(now.Subtract(PendingRetention), now);
            foreach (
                var fileName in _queueStore.ListRetentionFileNames(
                    now.Subtract(PermanentFileRetention)
                )
            )
            {
                if (_files.Exists(fileName))
                    _files.Delete(fileName);
            }
            EnforceSoftLimit(now);
        }

        private void EnforceSoftLimit(DateTimeOffset now)
        {
            var total = _files
                .EnumerateBundleFileNames()
                .Where(_files.Exists)
                .Sum(_files.GetLength);
            if (total <= SoftLimitBytes)
                return;
            foreach (
                var fileName in _queueStore.ListReclaimFileNames(now.Subtract(PendingRetention))
            )
            {
                if (total <= SoftLimitBytes)
                    break;
                if (!_files.Exists(fileName))
                    continue;
                var length = _files.GetLength(fileName);
                _files.Delete(fileName);
                total -= length;
            }
        }

        private sealed class ArmSubscriptions(IDisposable first, IDisposable second) : IDisposable
        {
            public void Dispose()
            {
                first.Dispose();
                second.Dispose();
            }
        }
    }
}
