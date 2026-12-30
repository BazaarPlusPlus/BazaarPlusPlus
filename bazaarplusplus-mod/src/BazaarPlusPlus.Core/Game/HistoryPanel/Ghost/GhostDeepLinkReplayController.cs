#nullable enable
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Data;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public readonly record struct GhostDeepLinkReadiness(
    bool IsInGameRun,
    bool HasActiveRun,
    bool IsLobbyActive,
    bool HasSavedReplaySession,
    bool IsFullRunReplayActive,
    string? AccountId
);

public static class GhostDeepLinkGate
{
    public static bool CanLaunch(GhostDeepLinkReadiness readiness) =>
        !readiness.IsInGameRun
        && !readiness.HasActiveRun
        && readiness.IsLobbyActive
        && !readiness.HasSavedReplaySession
        && !readiness.IsFullRunReplayActive
        && !string.IsNullOrWhiteSpace(readiness.AccountId);
}

public enum GhostDeepLinkOutcome
{
    Idle,
    Deferred,
    Expired,
    Launched,
    AbortedUnsafeAtCommit,
    ResolveFailed,
    DownloadFailed,
    ReplayRejected,
}

public readonly struct GhostDeepLinkAttemptResult
{
    private GhostDeepLinkAttemptResult(
        GhostDeepLinkOutcome outcome,
        string? localBattleId,
        string? errorCode
    )
    {
        Outcome = outcome;
        LocalBattleId = localBattleId;
        ErrorCode = errorCode;
    }

    public GhostDeepLinkOutcome Outcome { get; }
    public string? LocalBattleId { get; }
    public string? ErrorCode { get; }

    public static GhostDeepLinkAttemptResult Of(
        GhostDeepLinkOutcome outcome,
        string? localBattleId = null,
        string? errorCode = null
    ) => new(outcome, localBattleId, errorCode);
}

/// <summary>
/// Coordinates Ghost notification deep-links into single-battle replay without ever interrupting an
/// active or resumable run or triggering a full 200-row Ghost discovery sync.
/// </summary>
public sealed class GhostDeepLinkReplayController
{
    private static readonly TimeSpan PendingLocatorTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DuplicateLaunchWindow = TimeSpan.FromSeconds(10);
    private static readonly int[] TransientBackoffSeconds = [5, 15, 45];
    private const int MaxTransientAttempts = 3;

    private readonly GhostBattleSyncService _syncService;
    private readonly Func<ISavedReplayRuntime?> _replayRuntimeAccessor;
    private readonly string _replayDirectoryPath;
    private readonly Action? _beforeReplay;
    private readonly Func<GhostDeepLinkReadiness> _readinessProbe;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Action<string>? _onBattleImported;
    private readonly object _pendingLock = new();
    private readonly SemaphoreSlim _processGate = new(1, 1);

    private PendingLocator? _pending;
    private string? _lastLaunchedLocator;
    private DateTimeOffset _lastLaunchedAtUtc;

    public GhostDeepLinkReplayController(
        GhostBattleSyncService syncService,
        Func<ISavedReplayRuntime?> replayRuntimeAccessor,
        string replayDirectoryPath,
        Func<GhostDeepLinkReadiness> readinessProbe,
        Func<DateTimeOffset>? utcNow = null,
        Action<string>? onBattleImported = null,
        Action? beforeReplay = null
    )
    {
        _syncService = syncService ?? throw new ArgumentNullException(nameof(syncService));
        _replayRuntimeAccessor =
            replayRuntimeAccessor ?? throw new ArgumentNullException(nameof(replayRuntimeAccessor));
        _replayDirectoryPath = replayDirectoryPath ?? string.Empty;
        _readinessProbe = readinessProbe ?? throw new ArgumentNullException(nameof(readinessProbe));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _onBattleImported = onBattleImported;
        _beforeReplay = beforeReplay;
    }

    public bool HasPendingLocator
    {
        get
        {
            lock (_pendingLock)
                return _pending != null;
        }
    }

    public bool EnqueueLocator(string? locator)
    {
        var trimmed = locator?.Trim();
        if (!GhostBattleSyncService.IsValidLocator(trimmed))
            return false;
        var now = _utcNow();
        lock (_pendingLock)
        {
            if (
                _pending != null
                && string.Equals(_pending.Locator, trimmed, StringComparison.Ordinal)
            )
                return true;
            if (
                string.Equals(_lastLaunchedLocator, trimmed, StringComparison.Ordinal)
                && now - _lastLaunchedAtUtc < DuplicateLaunchWindow
            )
                return false;
            _pending = new PendingLocator(trimmed!, now.Add(PendingLocatorTtl));
        }
        return true;
    }

    public void ClearPending()
    {
        lock (_pendingLock)
            _pending = null;
    }

    public async Task<GhostDeepLinkAttemptResult> TryProcessPendingAsync(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Keep Unity's SynchronizationContext across awaits so _readinessProbe() and ReplayLoadedBattle()
        // always execute on the host's main thread.
        if (!await _processGate.WaitAsync(0, cancellationToken))
            return GhostDeepLinkAttemptResult.Of(GhostDeepLinkOutcome.Deferred);

        try
        {
            PendingLocator? current;
            lock (_pendingLock)
                current = _pending;

            if (current == null)
                return GhostDeepLinkAttemptResult.Of(GhostDeepLinkOutcome.Idle);

            var now = _utcNow();
            if (now >= current.ExpiresAtUtc)
            {
                ClearIfMatches(current);
                return GhostDeepLinkAttemptResult.Of(GhostDeepLinkOutcome.Expired);
            }

            if (now < current.NextAttemptAtUtc)
                return GhostDeepLinkAttemptResult.Of(GhostDeepLinkOutcome.Deferred);

            var initialReadiness = _readinessProbe();
            if (!GhostDeepLinkGate.CanLaunch(initialReadiness))
                return GhostDeepLinkAttemptResult.Of(GhostDeepLinkOutcome.Deferred);

            var runtime = _replayRuntimeAccessor();
            if (runtime == null || !runtime.CanReplaySavedCombats(out _))
                return GhostDeepLinkAttemptResult.Of(GhostDeepLinkOutcome.Deferred);

            var resolved = await _syncService.ResolveAndImportLocatorAsync(
                current.Locator,
                cancellationToken
            );
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsCurrentPending(current))
                return GhostDeepLinkAttemptResult.Of(GhostDeepLinkOutcome.Deferred);

            if (!resolved.Succeeded || string.IsNullOrEmpty(resolved.LocalBattleId))
            {
                if (IsTerminalResolveFailure(resolved))
                    ClearIfMatches(current);
                else
                    RecordTransientFailure(current, resolved.RetryAfterSeconds);
                return GhostDeepLinkAttemptResult.Of(
                    GhostDeepLinkOutcome.ResolveFailed,
                    errorCode: resolved.Error
                );
            }

            _onBattleImported?.Invoke(resolved.LocalBattleId!);

            var download = await _syncService.DownloadReplayAsync(
                resolved.LocalBattleId!,
                _replayDirectoryPath,
                cancellationToken
            );
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsCurrentPending(current))
                return GhostDeepLinkAttemptResult.Of(GhostDeepLinkOutcome.Deferred);

            if (!download.Succeeded || download.Payload == null)
            {
                if (IsTerminalDownloadFailure(download))
                    ClearIfMatches(current);
                else
                    RecordTransientFailure(current, retryAfterSeconds: null);
                return GhostDeepLinkAttemptResult.Of(
                    GhostDeepLinkOutcome.DownloadFailed,
                    resolved.LocalBattleId,
                    download.Error
                );
            }

            // Re-check cancellation, replacement, TTL, and lobby/run safety right before commit.
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrentPending(current))
                return GhostDeepLinkAttemptResult.Of(GhostDeepLinkOutcome.Deferred);

            if (_utcNow() >= current.ExpiresAtUtc)
            {
                ClearIfMatches(current);
                return GhostDeepLinkAttemptResult.Of(
                    GhostDeepLinkOutcome.Expired,
                    resolved.LocalBattleId
                );
            }

            var commitReadiness = _readinessProbe();
            var sameAccount = string.Equals(
                commitReadiness.AccountId?.Trim(),
                initialReadiness.AccountId?.Trim(),
                StringComparison.Ordinal
            );
            if (!GhostDeepLinkGate.CanLaunch(commitReadiness) || !sameAccount)
            {
                // Account switch drops the tap permanently; starting a run defers it safely until lobby.
                if (!sameAccount)
                    ClearIfMatches(current);
                return GhostDeepLinkAttemptResult.Of(
                    GhostDeepLinkOutcome.AbortedUnsafeAtCommit,
                    resolved.LocalBattleId
                );
            }

            var commitRuntime = _replayRuntimeAccessor();
            if (commitRuntime != null)
                _beforeReplay?.Invoke();
            if (
                commitRuntime == null
                || !commitRuntime.ReplayLoadedBattle(
                    download.Payload.BattleManifest,
                    download.Payload.ReplayPayload,
                    recordVideo: false,
                    CombatReplayPlaybackSource.ImportedGhost
                )
            )
            {
                ClearIfMatches(current);
                return GhostDeepLinkAttemptResult.Of(
                    GhostDeepLinkOutcome.ReplayRejected,
                    resolved.LocalBattleId
                );
            }

            lock (_pendingLock)
            {
                _lastLaunchedLocator = current.Locator;
                _lastLaunchedAtUtc = _utcNow();
                if (ReferenceEquals(_pending, current))
                    _pending = null;
            }
            return GhostDeepLinkAttemptResult.Of(
                GhostDeepLinkOutcome.Launched,
                resolved.LocalBattleId
            );
        }
        finally
        {
            _processGate.Release();
        }
    }

    private static bool IsTerminalResolveFailure(GhostBattleResolveImportResult resolved) =>
        resolved.StatusCode is 400 or 403 or 404 or 409
        || string.Equals(resolved.Error, "invalid_locator", StringComparison.Ordinal)
        || string.Equals(resolved.Error, "ghost_account_mismatch", StringComparison.Ordinal)
        || string.Equals(resolved.Error, "account_mismatch", StringComparison.Ordinal);

    private static bool IsTerminalDownloadFailure(GhostBattleReplayDownloadResult download) =>
        download.Availability is ReplayAvailability.Expired or ReplayAvailability.Unavailable
        || string.Equals(download.Error, "ghost_account_mismatch", StringComparison.Ordinal)
        || string.Equals(download.Error, "ghost_bundle_identity_mismatch", StringComparison.Ordinal)
        || string.Equals(download.Error, "ghost_run_identity_mismatch", StringComparison.Ordinal)
        || string.Equals(
            download.Error,
            "ghost_battle_replay_incomplete",
            StringComparison.Ordinal
        );

    private void RecordTransientFailure(PendingLocator current, int? retryAfterSeconds)
    {
        var now = _utcNow();
        lock (_pendingLock)
        {
            if (!ReferenceEquals(_pending, current))
                return;
            current.TransientFailureCount++;
            if (current.TransientFailureCount >= MaxTransientAttempts)
            {
                _pending = null;
                return;
            }
            var idx = Math.Min(
                current.TransientFailureCount - 1,
                TransientBackoffSeconds.Length - 1
            );
            var delaySeconds = Math.Max(TransientBackoffSeconds[idx], retryAfterSeconds ?? 0);
            current.NextAttemptAtUtc = now.AddSeconds(delaySeconds);
        }
    }

    private bool IsCurrentPending(PendingLocator expected)
    {
        lock (_pendingLock)
            return ReferenceEquals(_pending, expected);
    }

    private void ClearIfMatches(PendingLocator expected)
    {
        lock (_pendingLock)
        {
            if (ReferenceEquals(_pending, expected))
                _pending = null;
        }
    }

    private sealed class PendingLocator
    {
        public PendingLocator(string locator, DateTimeOffset expiresAtUtc)
        {
            Locator = locator;
            ExpiresAtUtc = expiresAtUtc;
            NextAttemptAtUtc = DateTimeOffset.MinValue;
        }

        public string Locator { get; }
        public DateTimeOffset ExpiresAtUtc { get; }
        public DateTimeOffset NextAttemptAtUtc { get; set; }
        public int TransientFailureCount { get; set; }
    }
}
