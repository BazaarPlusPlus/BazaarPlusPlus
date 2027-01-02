#nullable enable
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public sealed class ExternalGhostPushDriver : IDisposable
{
    private const float PollIntervalSeconds = 0.5f;
    private readonly DirectGhostPushBridge? _direct;
    private readonly BppLogEvent _launched;
    private readonly BppLogEvent _failed;
    private const int SignOutConfirmationPolls = 3;
    private static readonly TimeSpan HostTapTtl = TimeSpan.FromMinutes(15);

    private static readonly HashSet<string> AllowedLogErrorCodes = new(StringComparer.Ordinal)
    {
        "rate_limited",
        "unauthorized",
        "not_found",
        "invalid_response",
        "invalid_request",
        "request_timeout",
        "transport_error",
        "invalid_body",
        "internal_error",
        "ghost_sync_rate_limited",
        "game_auth_unavailable",
        "game_account_id_required",
        "invalid_locator",
        "ghost_account_mismatch",
        "account_mismatch",
        "ghost_bundle_identity_mismatch",
        "ghost_run_identity_mismatch",
        "ghost_battle_replay_incomplete",
        "server_error",
        "http_error",
    };

    private readonly IExternalGhostPushBridge _bridge;
    private readonly GhostDeepLinkReplayController _deepLinkController;
    private readonly IRunContext _runContext;
    private readonly Func<ISavedReplayRuntime?> _savedReplays;
    private readonly Func<bool> _fullRunReplayActive;
    private readonly Func<bool> _lobbyActive;
    private readonly Func<ExternalGhostSessionSnapshot> _sessionProbe;
    private readonly Func<bool> _liveInGameOrSpectating;
    private readonly CancellationTokenSource _cts = new();

    private float _nextPollAt;
    private float _nextSessionHeartbeatAt;
    private int _consecutiveConfirmedSignOutPolls;
    private string? _lastConfirmedAccount;
    private ExternalGhostSessionSnapshot _lastSyncedSession = new(
        ExternalGhostSessionKind.Unavailable
    );
    private bool _hasSyncedSession;
    private bool _forceImmediateSync;
    private bool _syncInFlight;
    private bool _toggleInFlight;
    private (bool Enable, bool Replace, string? AccountId)? _queuedToggle;
    private GhostPushUiState? _optimisticUiState;
    private string? _activeTapId;
    private string? _activeTapLocator;
    private string? _pendingAckTapId;
    private bool _ackInFlight;
    private bool _processingDeepLink;
    private bool _disposed;

    public ExternalGhostPushDriver(
        IExternalGhostPushBridge bridge,
        GhostBattleSyncService syncService,
        IRunContext runContext,
        Func<ISavedReplayRuntime?> savedReplays,
        Func<bool> fullRunReplayActive,
        Func<bool> lobbyActive,
        string replayDirectoryPath,
        Action closeOpenPanel,
        Action<string> onBattleImported,
        Func<ExternalGhostSessionSnapshot> sessionProbe,
        Func<bool> liveInGameOrSpectating
    )
    {
        // A direct bridge completes calls inline and reads the live tap. A cached
        // bridge refreshes asynchronously and can persist opt-outs while offline.
        _direct = bridge as DirectGhostPushBridge;
        _launched =
            _direct != null
                ? new BppLogEvent(
                    BppLogFeatureScope.Android,
                    "android.ghost_push.deeplink_launched"
                )
                : new BppLogEvent(
                    BppLogFeatureScope.HistoryPanel,
                    "history_panel.desktop_ghost_push.deeplink_launched"
                );
        _failed =
            _direct != null
                ? new BppLogEvent(BppLogFeatureScope.Android, "android.ghost_push.deeplink_failed")
                : new BppLogEvent(
                    BppLogFeatureScope.HistoryPanel,
                    "history_panel.desktop_ghost_push.deeplink_failed"
                );
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _runContext = runContext ?? throw new ArgumentNullException(nameof(runContext));
        _savedReplays = savedReplays ?? throw new ArgumentNullException(nameof(savedReplays));
        _fullRunReplayActive =
            fullRunReplayActive ?? throw new ArgumentNullException(nameof(fullRunReplayActive));
        _lobbyActive = lobbyActive ?? throw new ArgumentNullException(nameof(lobbyActive));
        _sessionProbe = sessionProbe ?? throw new ArgumentNullException(nameof(sessionProbe));
        _liveInGameOrSpectating =
            liveInGameOrSpectating
            ?? throw new ArgumentNullException(nameof(liveInGameOrSpectating));
        _deepLinkController = new GhostDeepLinkReplayController(
            syncService,
            savedReplays,
            replayDirectoryPath,
            ReadReadiness,
            onBattleImported: onBattleImported,
            beforeReplay: closeOpenPanel,
            checkTapValidityAsync: CheckActiveTapOnHostAsync
        );
    }

    public GhostPushUiState ReadUiState()
    {
        if (_disposed)
            return GhostPushUiState.Unavailable;
        if (_optimisticUiState.HasValue)
            return _optimisticUiState.Value;
        if (_direct != null && !_bridge.IsAvailable)
            return GhostPushUiState.Unavailable;
        return _bridge.ReadUiState(_lastConfirmedAccount);
    }

    internal bool IsProcessingDeepLink => _processingDeepLink;

    public void NotifyWindowFocused()
    {
        if (!_disposed)
            _forceImmediateSync = true;
    }

    public bool Toggle(bool enable)
    {
        if (_disposed)
            return false;

        if (_direct != null)
            return ToggleDirect(enable);

        var targetAccount = _lastConfirmedAccount;
        if (!enable)
        {
            if (string.IsNullOrEmpty(targetAccount) && !_bridge.IsAvailable)
                return false;
            ClearPendingTapState();
            _optimisticUiState = GhostPushUiState.Disabling;
            _queuedToggle = (false, false, targetAccount);
            if (!_toggleInFlight)
                _ = DrainToggleQueueAsync(_cts.Token);
            return true;
        }

        if (!_bridge.IsAvailable || string.IsNullOrEmpty(targetAccount))
            return false;

        var replace = ReadUiState() == GhostPushUiState.ConflictOtherDevice;
        _optimisticUiState = GhostPushUiState.Enabling;
        _queuedToggle = (true, replace, targetAccount);
        if (!_toggleInFlight)
            _ = DrainToggleQueueAsync(_cts.Token);
        return true;
    }

    private bool ToggleDirect(bool enable)
    {
        if (!_bridge.IsAvailable)
        {
            if (!enable)
                _optimisticUiState = GhostPushUiState.Disabling;
            return false;
        }
        _optimisticUiState = null;
        if (!enable)
            ClearPendingTapState();
        var replace = enable && ReadUiState() == GhostPushUiState.ConflictOtherDevice;
        var accepted = _direct!.SetEnabled(enable, replace);
        if (!enable && !accepted)
            _optimisticUiState = GhostPushUiState.Disabling;
        return accepted;
    }

    public void Tick(float nowSeconds)
    {
        if (_disposed || nowSeconds < _nextPollAt)
            return;
        _nextPollAt = nowSeconds + PollIntervalSeconds;

        if (_direct != null)
        {
            if (!_bridge.IsAvailable)
                return;
            if (_optimisticUiState == GhostPushUiState.Disabling)
                ToggleDirect(false);
        }

        if (!_toggleInFlight && _queuedToggle.HasValue)
            _ = DrainToggleQueueAsync(_cts.Token);

        if (!_ackInFlight && !string.IsNullOrEmpty(_pendingAckTapId))
            _ = TryFlushPendingAckAsync(_cts.Token);

        if (!_syncInFlight)
            _ = StepSessionAndTapAsync(nowSeconds, _cts.Token);

        PollTappedNotification();

        if (!_processingDeepLink && _deepLinkController.HasPendingLocator)
            _ = ProcessPendingDeepLinkAsync(_cts.Token);
    }

    private async Task DrainToggleQueueAsync(CancellationToken ct)
    {
        _toggleInFlight = true;
        try
        {
            while (!ct.IsCancellationRequested && _queuedToggle is { } next)
            {
                _queuedToggle = null;
                var ok = await _bridge
                    .SetEnabledAsync(next.Enable, next.Replace, next.AccountId, ct)
                    .ConfigureAwait(true);
                if (_queuedToggle == null)
                {
                    _optimisticUiState = null;
                    if (!ok && !next.Enable)
                    {
                        _queuedToggle = next;
                        break;
                    }
                    _forceImmediateSync = true;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            _optimisticUiState = null;
        }
        finally
        {
            _toggleInFlight = false;
        }
    }

    private async Task StepSessionAndTapAsync(float nowSeconds, CancellationToken ct)
    {
        var raw = _sessionProbe();
        ExternalGhostSessionSnapshot effective;

        if (
            raw.Kind == ExternalGhostSessionKind.SignedIn
            && !string.IsNullOrWhiteSpace(raw.AccountId)
            && !string.IsNullOrWhiteSpace(raw.GameToken)
        )
        {
            _consecutiveConfirmedSignOutPolls = 0;
            var normalizedAccount = raw.AccountId!.Trim();
            if (
                _lastConfirmedAccount != null
                && !string.Equals(
                    _lastConfirmedAccount,
                    normalizedAccount,
                    StringComparison.Ordinal
                )
            )
            {
                ClearPendingTapState();
            }
            _lastConfirmedAccount = normalizedAccount;
            effective = new ExternalGhostSessionSnapshot(
                ExternalGhostSessionKind.SignedIn,
                normalizedAccount,
                raw.GameToken!.Trim(),
                string.IsNullOrWhiteSpace(raw.AuthProvider) ? "sdk" : raw.AuthProvider.Trim(),
                raw.Platform,
                raw.Flavor,
                raw.UploadEligible,
                raw.GamePath,
                raw.Locale
            );
        }
        else if (raw.Kind == ExternalGhostSessionKind.SignedOut && _lastConfirmedAccount != null)
        {
            _consecutiveConfirmedSignOutPolls++;
            if (_consecutiveConfirmedSignOutPolls < SignOutConfirmationPolls)
                return;

            _syncInFlight = true;
            try
            {
                var signOutSnap = new ExternalGhostSessionSnapshot(
                    ExternalGhostSessionKind.SignedOut,
                    UploadEligible: raw.UploadEligible,
                    GamePath: raw.GamePath,
                    Locale: raw.Locale
                );
                var outRes = await _bridge.SyncSessionAsync(signOutSnap, ct).ConfigureAwait(true);
                if (outRes.Accepted || outRes.OfflineDisablePersisted)
                {
                    ClearPendingTapState();
                    _lastConfirmedAccount = null;
                    _lastSyncedSession = signOutSnap;
                    _hasSyncedSession = true;
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                _syncInFlight = false;
            }
            return;
        }
        else
        {
            if (raw.Kind == ExternalGhostSessionKind.Unavailable)
                _consecutiveConfirmedSignOutPolls = 0;
            effective = new ExternalGhostSessionSnapshot(
                ExternalGhostSessionKind.Unavailable,
                UploadEligible: raw.UploadEligible,
                GamePath: raw.GamePath,
                Locale: raw.Locale
            );
        }

        _syncInFlight = true;
        try
        {
            var tapHint =
                _direct == null
                && _activeTapId == null
                && effective.Kind == ExternalGhostSessionKind.SignedIn
                && await _bridge.HasTapHintAsync(ct).ConfigureAwait(true);

            var shouldSync =
                _forceImmediateSync
                || tapHint
                || !_hasSyncedSession
                || !effective.Equals(_lastSyncedSession)
                || (
                    nowSeconds >= _nextSessionHeartbeatAt
                    && (_direct == null || effective.Kind == ExternalGhostSessionKind.SignedIn)
                )
                || (_direct == null && _processingDeepLink);

            if (!shouldSync)
                return;

            _forceImmediateSync = false;
            if (_direct == null)
                _nextSessionHeartbeatAt = nowSeconds + 15f;
            var outcome = await _bridge.SyncSessionAsync(effective, ct).ConfigureAwait(true);
            if (outcome.Accepted)
            {
                _lastSyncedSession = effective;
                _hasSyncedSession = true;
                if (_direct != null)
                {
                    _nextSessionHeartbeatAt = nowSeconds + 30f;
                    return;
                }
                PollTappedNotification();
                if (!_processingDeepLink && _deepLinkController.HasPendingLocator)
                    _ = ProcessPendingDeepLinkAsync(ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _syncInFlight = false;
        }
    }

    private void PollTappedNotification()
    {
        var peek = _bridge.PeekTap();
        if (peek.Status == ExternalGhostTapPeekStatus.Unavailable)
            return;
        if (peek.Status == ExternalGhostTapPeekStatus.None || peek.Tap == null)
        {
            _pendingAckTapId = null;
            if (_activeTapId != null && !_processingDeepLink)
            {
                _activeTapId = null;
                _activeTapLocator = null;
                _deepLinkController.ClearPending();
            }
            return;
        }

        var tap = peek.Tap;
        if (
            string.Equals(tap.TapId, _activeTapId, StringComparison.Ordinal)
            || string.Equals(tap.TapId, _pendingAckTapId, StringComparison.Ordinal)
        )
        {
            return;
        }

        if (
            !string.IsNullOrEmpty(tap.AccountId)
            && !string.IsNullOrEmpty(_lastConfirmedAccount)
            && !string.Equals(tap.AccountId, _lastConfirmedAccount, StringComparison.Ordinal)
        )
        {
            _pendingAckTapId = tap.TapId;
            if (!_ackInFlight)
                _ = TryFlushPendingAckAsync(_cts.Token);
            return;
        }

        // The controller deduplicates by locator, but each tap has its own ID and deadline.
        if (_activeTapId != null)
            _deepLinkController.ClearPending();
        _activeTapId = tap.TapId;
        _activeTapLocator = tap.Locator;
        if (!_deepLinkController.EnqueueLocator(tap.Locator, ComputeTapDeadline(tap)))
            QueueAckIfMatches(tap.TapId, tap.Locator);
    }

    private static DateTimeOffset? ComputeTapDeadline(ExternalGhostTap tap)
    {
        DateTimeOffset? candidate = null;
        if (tap.ExpiresAtMs > 0)
        {
            try
            {
                candidate = DateTimeOffset.FromUnixTimeMilliseconds(tap.ExpiresAtMs);
            }
            catch (ArgumentOutOfRangeException) { }
        }
        if (tap.TappedAtMs > 0)
        {
            try
            {
                var tapTtlDeadline = DateTimeOffset
                    .FromUnixTimeMilliseconds(tap.TappedAtMs)
                    .Add(HostTapTtl);
                if (!candidate.HasValue || tapTtlDeadline < candidate.Value)
                    candidate = tapTtlDeadline;
            }
            catch (ArgumentOutOfRangeException) { }
        }
        return candidate;
    }

    private async Task<GhostTapCommitValidity> CheckActiveTapOnHostAsync(CancellationToken ct)
    {
        var expectedTapId = _activeTapId;
        if (string.IsNullOrEmpty(expectedTapId))
            return GhostTapCommitValidity.Invalidated;
        return await _bridge.VerifyTapStillCurrentAsync(expectedTapId!, ct).ConfigureAwait(true);
    }

    private void ClearPendingTapState()
    {
        if (!string.IsNullOrEmpty(_activeTapId))
        {
            _pendingAckTapId = _activeTapId;
            if (!_ackInFlight)
                _ = TryFlushPendingAckAsync(_cts.Token);
        }
        _activeTapId = null;
        _activeTapLocator = null;
        _deepLinkController.ClearPending();
    }

    private async Task TryFlushPendingAckAsync(CancellationToken ct)
    {
        var targetId = _pendingAckTapId;
        if (string.IsNullOrEmpty(targetId))
            return;

        _ackInFlight = true;
        try
        {
            var peek = _bridge.PeekTap();
            if (_direct != null && peek.Status == ExternalGhostTapPeekStatus.Unavailable)
                return;
            if (
                peek.Status == ExternalGhostTapPeekStatus.None
                || (
                    peek.Status == ExternalGhostTapPeekStatus.Present
                    && !string.Equals(peek.Tap?.TapId, targetId, StringComparison.Ordinal)
                )
            )
            {
                if (string.Equals(_pendingAckTapId, targetId, StringComparison.Ordinal))
                    _pendingAckTapId = null;
                return;
            }

            if (await _bridge.TryAckTapAsync(targetId!, ct).ConfigureAwait(true))
            {
                if (string.Equals(_activeTapId, targetId, StringComparison.Ordinal))
                {
                    _activeTapId = null;
                    _activeTapLocator = null;
                }
                if (string.Equals(_pendingAckTapId, targetId, StringComparison.Ordinal))
                    _pendingAckTapId = null;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _ackInFlight = false;
        }
    }

    private async Task ProcessPendingDeepLinkAsync(CancellationToken ct)
    {
        _processingDeepLink = true;
        var tapId = _activeTapId;
        var locator = _activeTapLocator;
        try
        {
            var result = await _deepLinkController.TryProcessPendingAsync(ct).ConfigureAwait(true);
            if (result.Outcome == GhostDeepLinkOutcome.Launched)
            {
                QueueAckIfMatches(tapId, locator);
                BppLog.InfoEvent(_launched);
            }
            else if (
                result.IsTerminal
                && result.Outcome
                    is GhostDeepLinkOutcome.Expired
                        or GhostDeepLinkOutcome.ResolveFailed
                        or GhostDeepLinkOutcome.DownloadFailed
                        or GhostDeepLinkOutcome.ReplayRejected
                        or GhostDeepLinkOutcome.AbortedUnsafeAtCommit
            )
            {
                QueueAckIfMatches(tapId, locator);
                PollTappedNotification();
                BppLog.WarnEvent(
                    _failed,
                    ("outcome", result.Outcome),
                    ("error", SanitizeLogToken(result.ErrorCode))
                );
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            BppLog.WarnEvent(_failed, ("error", ex.GetType().Name));
        }
        finally
        {
            _processingDeepLink = false;
        }
    }

    private void QueueAckIfMatches(string? tapId, string? locator)
    {
        if (string.IsNullOrEmpty(tapId))
            return;
        if (
            string.Equals(_activeTapId, tapId, StringComparison.Ordinal)
            && string.Equals(_activeTapLocator, locator, StringComparison.Ordinal)
        )
        {
            _activeTapId = null;
            _activeTapLocator = null;
            _pendingAckTapId = tapId;
            if (!_ackInFlight)
                _ = TryFlushPendingAckAsync(_cts.Token);
        }
    }

    private GhostDeepLinkReadiness ReadReadiness()
    {
        var inGameRun = _runContext.IsInGameRun || _liveInGameOrSpectating();
        var lobbyActive = false;
        try
        {
            lobbyActive = _lobbyActive();
        }
        catch
        {
            lobbyActive = false;
        }

        var savedReplayActive = _savedReplays()?.HasSavedReplaySession == true;
        var session = _sessionProbe();
        var signedInAccount =
            session.Kind == ExternalGhostSessionKind.SignedIn
            && !string.IsNullOrWhiteSpace(session.AccountId)
                ? session.AccountId!.Trim()
                : null;
        return new GhostDeepLinkReadiness(
            IsInGameRun: inGameRun,
            IsLobbyActive: lobbyActive,
            HasSavedReplaySession: savedReplayActive,
            IsFullRunReplayActive: _fullRunReplayActive(),
            AccountId: signedInAccount
        );
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _cts.Cancel();
        }
        catch { }
        _cts.Dispose();
        _bridge.Dispose();
    }

    public static GhostPushUiState MapUiStateCode(int code) =>
        code switch
        {
            1 => GhostPushUiState.SignInRequired,
            2 => GhostPushUiState.Enabling,
            3 => GhostPushUiState.Disabling,
            4 => GhostPushUiState.ConflictOtherDevice,
            5 => GhostPushUiState.PermissionDenied,
            6 => GhostPushUiState.Enabled,
            7 => GhostPushUiState.Disabled,
            _ => GhostPushUiState.Unavailable,
        };

    public static string SanitizeLogToken(string? code) =>
        !string.IsNullOrWhiteSpace(code) && AllowedLogErrorCodes.Contains(code!.Trim())
            ? code.Trim()
            : "other";
}
