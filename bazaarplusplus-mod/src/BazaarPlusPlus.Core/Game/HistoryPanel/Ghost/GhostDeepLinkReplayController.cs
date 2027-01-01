#nullable enable
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Data;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public readonly record struct GhostDeepLinkReadiness(
    bool IsInGameRun,
    bool IsLobbyActive,
    bool HasSavedReplaySession,
    bool IsFullRunReplayActive,
    string? AccountId
);

public static class GhostDeepLinkGate
{
    public static bool CanLaunch(GhostDeepLinkReadiness readiness) =>
        !readiness.IsInGameRun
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

public enum GhostTapCommitValidity
{
    Valid = 0,
    Invalidated = 1,
    TransientlyUnavailable = 2,
}

public readonly struct GhostDeepLinkAttemptResult
{
    private GhostDeepLinkAttemptResult(
        GhostDeepLinkOutcome outcome,
        string? localBattleId,
        string? errorCode,
        bool isTerminal
    )
    {
        Outcome = outcome;
        LocalBattleId = localBattleId;
        ErrorCode = errorCode;
        IsTerminal = isTerminal;
    }

    public GhostDeepLinkOutcome Outcome { get; }
    public string? LocalBattleId { get; }
    public string? ErrorCode { get; }
    public bool IsTerminal { get; }

    public static GhostDeepLinkAttemptResult Of(
        GhostDeepLinkOutcome outcome,
        string? localBattleId = null,
        string? errorCode = null,
        bool isTerminal = false
    ) => new(outcome, localBattleId, errorCode, isTerminal);
}

/// <summary>
/// Coordinates Ghost notification deep-links into single-battle replay without ever interrupting an
/// active gameplay session or triggering a full 200-row Ghost discovery sync.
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
    private readonly Func<GhostTapCommitValidity>? _checkTapValidity;
    private readonly Func<CancellationToken, Task<GhostTapCommitValidity>>? _checkTapValidityAsync;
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
        Action? beforeReplay = null,
        Func<bool>? isTapStillValid = null,
        Func<GhostTapCommitValidity>? checkTapValidity = null,
        Func<CancellationToken, Task<GhostTapCommitValidity>>? checkTapValidityAsync = null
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
        _checkTapValidityAsync = checkTapValidityAsync;
        _checkTapValidity =
            checkTapValidity
            ?? (
                isTapStillValid == null
                    ? null
                    : () =>
                        isTapStillValid()
                            ? GhostTapCommitValidity.Valid
                            : GhostTapCommitValidity.Invalidated
            );
    }

    public bool HasPendingLocator
    {
        get
        {
            lock (_pendingLock)
                return _pending != null;
        }
    }

    public bool EnqueueLocator(string? locator, DateTimeOffset? expiresAtUtc = null)
    {
        var trimmed = locator?.Trim();
        if (!GhostBattleSyncService.IsValidLocator(trimmed))
            return false;
        var now = _utcNow();
        var defaultExpiry = now.Add(PendingLocatorTtl);
        var effectiveExpiry =
            expiresAtUtc.HasValue && expiresAtUtc.Value < defaultExpiry
                ? expiresAtUtc.Value
                : defaultExpiry;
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
            _pending = new PendingLocator(trimmed!, effectiveExpiry);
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
                return GhostDeepLinkAttemptResult.Of(
                    GhostDeepLinkOutcome.Expired,
                    isTerminal: true
                );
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
                // Local shared-cooldown or local identity/auth warmup deferral did not send a
                // resolve request; wait without burning transient network retry attempts.
                if (
                    string.Equals(
                        resolved.Error,
                        "ghost_sync_rate_limited",
                        StringComparison.Ordinal
                    )
                    || string.Equals(
                        resolved.Error,
                        "player_account_id_unavailable",
                        StringComparison.Ordinal
                    )
                    || string.Equals(
                        resolved.Error,
                        "game_auth_unavailable",
                        StringComparison.Ordinal
                    )
                )
                {
                    DeferWithoutConsumingAttempt(current, resolved.RetryAfterSeconds ?? 2);
                    return GhostDeepLinkAttemptResult.Of(
                        GhostDeepLinkOutcome.Deferred,
                        errorCode: resolved.Error,
                        isTerminal: false
                    );
                }
                var terminal = IsTerminalResolveFailure(resolved);
                if (terminal)
                    ClearIfMatches(current);
                else
                    terminal = RecordTransientFailure(current, resolved.RetryAfterSeconds);
                return GhostDeepLinkAttemptResult.Of(
                    GhostDeepLinkOutcome.ResolveFailed,
                    errorCode: resolved.Error,
                    isTerminal: terminal
                );
            }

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
                if (
                    string.Equals(
                        download.Error,
                        "player_account_id_unavailable",
                        StringComparison.Ordinal
                    )
                    || string.Equals(
                        download.Error,
                        "game_auth_unavailable",
                        StringComparison.Ordinal
                    )
                )
                {
                    DeferWithoutConsumingAttempt(current, 2);
                    return GhostDeepLinkAttemptResult.Of(
                        GhostDeepLinkOutcome.Deferred,
                        resolved.LocalBattleId,
                        download.Error,
                        isTerminal: false
                    );
                }
                var terminal = IsTerminalDownloadFailure(download);
                if (terminal)
                    ClearIfMatches(current);
                else
                    terminal = RecordTransientFailure(current, retryAfterSeconds: null);
                return GhostDeepLinkAttemptResult.Of(
                    GhostDeepLinkOutcome.DownloadFailed,
                    resolved.LocalBattleId,
                    download.Error,
                    isTerminal: terminal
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
                    resolved.LocalBattleId,
                    isTerminal: true
                );
            }

            if (_checkTapValidityAsync != null || _checkTapValidity != null)
            {
                var tapValidity =
                    _checkTapValidityAsync != null
                        ? await _checkTapValidityAsync(cancellationToken)
                        : _checkTapValidity!();
                if (tapValidity == GhostTapCommitValidity.Invalidated)
                {
                    ClearIfMatches(current);
                    return GhostDeepLinkAttemptResult.Of(
                        GhostDeepLinkOutcome.AbortedUnsafeAtCommit,
                        resolved.LocalBattleId,
                        isTerminal: true
                    );
                }
                if (tapValidity == GhostTapCommitValidity.TransientlyUnavailable)
                {
                    DeferWithoutConsumingAttempt(current, 2);
                    return GhostDeepLinkAttemptResult.Of(
                        GhostDeepLinkOutcome.AbortedUnsafeAtCommit,
                        resolved.LocalBattleId,
                        isTerminal: false
                    );
                }

                // Re-verify cancellation, pending identity, and TTL after awaiting async host tap check.
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrentPending(current))
                    return GhostDeepLinkAttemptResult.Of(GhostDeepLinkOutcome.Deferred);

                if (_utcNow() >= current.ExpiresAtUtc)
                {
                    ClearIfMatches(current);
                    return GhostDeepLinkAttemptResult.Of(
                        GhostDeepLinkOutcome.Expired,
                        resolved.LocalBattleId,
                        isTerminal: true
                    );
                }
            }

            var commitReadiness = _readinessProbe();
            var commitAccount = commitReadiness.AccountId?.Trim();
            var initialAccount = initialReadiness.AccountId?.Trim();
            var switchedAccount =
                !string.IsNullOrEmpty(commitAccount)
                && !string.Equals(commitAccount, initialAccount, StringComparison.Ordinal);
            var sameAccount = string.Equals(
                commitAccount,
                initialAccount,
                StringComparison.Ordinal
            );
            if (!GhostDeepLinkGate.CanLaunch(commitReadiness) || !sameAccount)
            {
                // Confirmed account switch drops the tap permanently; transient unreadable account
                // or starting a run defers it safely until lobby.
                if (switchedAccount)
                    ClearIfMatches(current);
                return GhostDeepLinkAttemptResult.Of(
                    GhostDeepLinkOutcome.AbortedUnsafeAtCommit,
                    resolved.LocalBattleId,
                    isTerminal: switchedAccount
                );
            }

            var commitRuntime = _replayRuntimeAccessor();
            if (commitRuntime == null || !commitRuntime.CanReplaySavedCombats(out _))
            {
                return GhostDeepLinkAttemptResult.Of(
                    GhostDeepLinkOutcome.AbortedUnsafeAtCommit,
                    resolved.LocalBattleId,
                    isTerminal: false
                );
            }
            _beforeReplay?.Invoke();
            if (
                !commitRuntime.ReplayLoadedBattle(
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
                    resolved.LocalBattleId,
                    isTerminal: true
                );
            }

            _onBattleImported?.Invoke(resolved.LocalBattleId!);

            lock (_pendingLock)
            {
                _lastLaunchedLocator = current.Locator;
                _lastLaunchedAtUtc = _utcNow();
                if (ReferenceEquals(_pending, current))
                    _pending = null;
            }
            return GhostDeepLinkAttemptResult.Of(
                GhostDeepLinkOutcome.Launched,
                resolved.LocalBattleId,
                isTerminal: true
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

    private void DeferWithoutConsumingAttempt(PendingLocator current, int delaySeconds)
    {
        var now = _utcNow();
        lock (_pendingLock)
        {
            if (!ReferenceEquals(_pending, current))
                return;
            current.NextAttemptAtUtc = now.AddSeconds(Math.Max(1, delaySeconds));
        }
    }

    private bool RecordTransientFailure(PendingLocator current, int? retryAfterSeconds)
    {
        var now = _utcNow();
        lock (_pendingLock)
        {
            if (!ReferenceEquals(_pending, current))
                return false;
            current.TransientFailureCount++;
            if (current.TransientFailureCount >= MaxTransientAttempts)
            {
                _pending = null;
                return true;
            }
            var idx = Math.Min(
                current.TransientFailureCount - 1,
                TransientBackoffSeconds.Length - 1
            );
            var delaySeconds = Math.Max(TransientBackoffSeconds[idx], retryAfterSeconds ?? 0);
            current.NextAttemptAtUtc = now.AddSeconds(delaySeconds);
            return false;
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
