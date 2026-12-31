#nullable enable
using System.Globalization;
using System.Runtime.CompilerServices;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;

namespace BazaarPlusPlus.Android.Host;

/// <summary>
/// Thin frame-driven Android observer that synchronizes the live game session into Java's
/// single-writer Ghost Push coordinator and routes tapped notifications into single-battle replay.
/// </summary>
internal sealed class AndroidGhostPushObserver : IDisposable
{
    private const float PollIntervalSeconds = 0.5f;
    private const float SessionHeartbeatSeconds = 30.0f;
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

    private readonly AndroidGameStateProbe _gameStateProbe = new();
    private readonly IAndroidGhostPushBridge _bridge;
    private readonly GhostDeepLinkReplayController _deepLinkController;
    private readonly IRunContext _runContext;
    private readonly Func<ISavedReplayRuntime?> _savedReplays;
    private readonly Func<bool> _fullRunReplayActive;
    private readonly Func<bool> _lobbyActive;
    private readonly Func<GhostAndroidSessionSnapshot> _sessionProbe;
    private readonly Func<bool>? _liveInGameOrSpectatingOverride;
    private readonly CancellationTokenSource _cts = new();

    private float _nextPollAt;
    private float _nextSessionHeartbeatAt;
    private int _consecutiveConfirmedSignOutPolls;
    private string? _lastConfirmedAccount;
    private GhostAndroidSessionSnapshot _lastSyncedSession = new(
        GhostAndroidSessionKind.Unavailable
    );
    private bool _hasSyncedSession;
    private string? _activeTapId;
    private string? _activeTapLocator;
    private string? _pendingAckTapId;
    private bool _pendingDisableRetry;
    private bool _processingDeepLink;
    private bool _disposed;

    public AndroidGhostPushObserver(
        IAndroidGhostPushBridge bridge,
        GhostBattleSyncService syncService,
        IRunContext runContext,
        Func<ISavedReplayRuntime?> savedReplays,
        Func<bool> fullRunReplayActive,
        Func<bool> lobbyActive,
        string replayDirectoryPath,
        Action closeOpenPanel,
        Action<string> onBattleImported,
        Func<GhostAndroidSessionSnapshot>? sessionProbe = null,
        Func<bool>? liveInGameOrSpectatingOverride = null
    )
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _runContext = runContext ?? throw new ArgumentNullException(nameof(runContext));
        _savedReplays = savedReplays ?? throw new ArgumentNullException(nameof(savedReplays));
        _fullRunReplayActive =
            fullRunReplayActive ?? throw new ArgumentNullException(nameof(fullRunReplayActive));
        _lobbyActive = lobbyActive ?? throw new ArgumentNullException(nameof(lobbyActive));
        _sessionProbe = sessionProbe ?? ProbeLiveSession;
        _liveInGameOrSpectatingOverride = liveInGameOrSpectatingOverride;
        _deepLinkController = new GhostDeepLinkReplayController(
            syncService,
            savedReplays,
            replayDirectoryPath,
            ReadReadiness,
            onBattleImported: onBattleImported,
            beforeReplay: closeOpenPanel,
            checkTapValidity: CheckActiveTapOnHost
        );
    }

    public GhostPushUiState ReadUiState()
    {
        if (_disposed)
            return GhostPushUiState.Unavailable;
        if (_pendingDisableRetry)
            return GhostPushUiState.Disabling;
        return _bridge.IsAvailable
            ? _bridge.ReadUiState(_lastConfirmedAccount)
            : GhostPushUiState.Unavailable;
    }

    public bool Toggle(bool enable)
    {
        if (_disposed)
            return false;
        if (!enable)
        {
            if (!_bridge.IsAvailable)
            {
                _pendingDisableRetry = true;
                return false;
            }
            ClearPendingTapState();
            var accepted = _bridge.SetEnabled(enable: false, replace: false);
            _pendingDisableRetry = !accepted;
            return accepted;
        }
        if (!_bridge.IsAvailable)
            return false;
        _pendingDisableRetry = false;
        var replace = ReadUiState() == GhostPushUiState.ConflictOtherDevice;
        return _bridge.SetEnabled(enable: true, replace: replace);
    }

    public void Tick(float nowSeconds)
    {
        if (_disposed || nowSeconds < _nextPollAt)
            return;
        _nextPollAt = nowSeconds + PollIntervalSeconds;

        if (!_bridge.IsAvailable)
            return;

        if (_pendingDisableRetry)
        {
            ClearPendingTapState();
            if (_bridge.SetEnabled(enable: false, replace: false))
                _pendingDisableRetry = false;
        }

        SyncSessionToHost(nowSeconds);
        PollTappedNotification();

        if (!_processingDeepLink && _deepLinkController.HasPendingLocator)
        {
            using var scope = AndroidMainThread.Host.Enter();
            _ = ProcessPendingDeepLinkAsync(_cts.Token);
        }
    }

    private void SyncSessionToHost(float nowSeconds)
    {
        var raw = _sessionProbe();
        GhostAndroidSessionSnapshot effective;

        if (
            raw.Kind == GhostAndroidSessionKind.SignedIn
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
            effective = new GhostAndroidSessionSnapshot(
                GhostAndroidSessionKind.SignedIn,
                normalizedAccount,
                raw.GameToken!.Trim(),
                string.IsNullOrWhiteSpace(raw.AuthProvider) ? "sdk" : raw.AuthProvider.Trim(),
                raw.Platform,
                raw.Flavor
            );
        }
        else if (raw.Kind == GhostAndroidSessionKind.SignedOut && _lastConfirmedAccount != null)
        {
            _consecutiveConfirmedSignOutPolls++;
            if (_consecutiveConfirmedSignOutPolls < SignOutConfirmationPolls)
                return;
            effective = new GhostAndroidSessionSnapshot(GhostAndroidSessionKind.SignedOut);
            if (_bridge.SyncSession(effective))
            {
                ClearPendingTapState();
                _lastConfirmedAccount = null;
                _lastSyncedSession = effective;
                _hasSyncedSession = true;
            }
            return;
        }
        else
        {
            if (raw.Kind == GhostAndroidSessionKind.Unavailable)
                _consecutiveConfirmedSignOutPolls = 0;
            effective = new GhostAndroidSessionSnapshot(GhostAndroidSessionKind.Unavailable);
        }

        if (
            !_hasSyncedSession
            || !effective.Equals(_lastSyncedSession)
            || (
                effective.Kind == GhostAndroidSessionKind.SignedIn
                && nowSeconds >= _nextSessionHeartbeatAt
            )
        )
        {
            if (_bridge.SyncSession(effective))
            {
                _lastSyncedSession = effective;
                _hasSyncedSession = true;
                _nextSessionHeartbeatAt = nowSeconds + SessionHeartbeatSeconds;
            }
        }
    }

    private void PollTappedNotification()
    {
        if (!string.IsNullOrEmpty(_pendingAckTapId))
        {
            var peekForAck = _bridge.PeekTap();
            if (peekForAck.Status == GhostAndroidTapPeekStatus.Unavailable)
                return;
            if (
                peekForAck.Status == GhostAndroidTapPeekStatus.None
                || !string.Equals(peekForAck.Tap?.TapId, _pendingAckTapId, StringComparison.Ordinal)
                || _bridge.TryAckTap(_pendingAckTapId!)
            )
            {
                if (string.Equals(_activeTapId, _pendingAckTapId, StringComparison.Ordinal))
                {
                    _activeTapId = null;
                    _activeTapLocator = null;
                }
                _pendingAckTapId = null;
            }
            else
            {
                return;
            }
        }

        var peek = _bridge.PeekTap();
        if (peek.Status == GhostAndroidTapPeekStatus.Unavailable)
            return;
        if (peek.Status == GhostAndroidTapPeekStatus.None || peek.Tap == null)
        {
            if (_activeTapId != null && !_processingDeepLink)
            {
                _activeTapId = null;
                _activeTapLocator = null;
                _deepLinkController.ClearPending();
            }
            return;
        }
        var tap = peek.Tap;
        if (string.Equals(tap.TapId, _activeTapId, StringComparison.Ordinal))
            return;

        if (
            !string.IsNullOrEmpty(tap.AccountId)
            && !string.IsNullOrEmpty(_lastConfirmedAccount)
            && !string.Equals(tap.AccountId, _lastConfirmedAccount, StringComparison.Ordinal)
        )
        {
            _bridge.TryAckTap(tap.TapId);
            return;
        }

        var deadline = ComputeTapDeadline(tap);
        _activeTapId = tap.TapId;
        _activeTapLocator = tap.Locator;
        _deepLinkController.EnqueueLocator(tap.Locator, deadline);
    }

    private static DateTimeOffset? ComputeTapDeadline(GhostAndroidTap tap)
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

    private GhostTapCommitValidity CheckActiveTapOnHost()
    {
        if (string.IsNullOrEmpty(_activeTapId))
            return GhostTapCommitValidity.Invalidated;
        var peek = _bridge.PeekTap();
        if (peek.Status == GhostAndroidTapPeekStatus.Unavailable)
            return GhostTapCommitValidity.TransientlyUnavailable;
        return
            peek.Status == GhostAndroidTapPeekStatus.Present
            && peek.Tap != null
            && string.Equals(peek.Tap.TapId, _activeTapId, StringComparison.Ordinal)
            ? GhostTapCommitValidity.Valid
            : GhostTapCommitValidity.Invalidated;
    }

    private void ClearPendingTapState()
    {
        if (!string.IsNullOrEmpty(_activeTapId))
        {
            if (!_bridge.TryAckTap(_activeTapId!))
                _pendingAckTapId = _activeTapId;
            else
                _pendingAckTapId = null;
        }
        if (_pendingAckTapId == null)
        {
            _activeTapId = null;
            _activeTapLocator = null;
        }
        _deepLinkController.ClearPending();
    }

    private async Task ProcessPendingDeepLinkAsync(CancellationToken ct)
    {
        _processingDeepLink = true;
        var tapId = _activeTapId;
        var locator = _activeTapLocator;
        try
        {
            var result = await _deepLinkController.TryProcessPendingAsync(ct);
            if (result.Outcome == GhostDeepLinkOutcome.Launched)
            {
                AckTapIfMatches(tapId, locator);
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Android,
                        "android.ghost_push.deeplink_launched"
                    )
                );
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
                AckTapIfMatches(tapId, locator);
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Android,
                        "android.ghost_push.deeplink_failed"
                    ),
                    ("outcome", result.Outcome),
                    ("error", SanitizeLogToken(result.ErrorCode))
                );
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            BppLog.WarnEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.ghost_push.deeplink_failed"),
                ("error", ex.GetType().Name)
            );
        }
        finally
        {
            _processingDeepLink = false;
        }
    }

    private void AckTapIfMatches(string? tapId, string? locator)
    {
        if (string.IsNullOrEmpty(tapId))
            return;
        if (
            string.Equals(_activeTapId, tapId, StringComparison.Ordinal)
            && string.Equals(_activeTapLocator, locator, StringComparison.Ordinal)
        )
        {
            if (_bridge.TryAckTap(tapId!))
            {
                _activeTapId = null;
                _activeTapLocator = null;
                _pendingAckTapId = null;
            }
            else
            {
                _pendingAckTapId = tapId;
            }
        }
    }

    private GhostDeepLinkReadiness ReadReadiness()
    {
        var inGameRun = _runContext.IsInGameRun || IsLiveInGameRunOrSpectating();
        var lobbyActive = false;
        try
        {
            lobbyActive =
                _lobbyActive()
                && (_liveInGameOrSpectatingOverride != null || !IsIl2CppSceneTransitioning());
        }
        catch
        {
            lobbyActive = false;
        }

        var savedReplayActive = _savedReplays()?.HasSavedReplaySession == true;
        var session = _sessionProbe();
        var signedInAccount =
            session.Kind == GhostAndroidSessionKind.SignedIn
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsIl2CppSceneTransitioning() => Il2Cpp.SceneLoader.IsTransitioning;

    private bool IsLiveInGameRunOrSpectating()
    {
        if (_liveInGameOrSpectatingOverride != null)
            return _liveInGameOrSpectatingOverride();
        try
        {
            return _gameStateProbe.ComputeIsInGameRun()
                || AndroidGameStateProbe.IsSpectatingOrFailClosed();
        }
        catch
        {
            return true;
        }
    }

    private GhostAndroidSessionSnapshot ProbeLiveSession()
    {
        try
        {
            var session = AndroidClientCache.Session;
            if (session == null)
                return new GhostAndroidSessionSnapshot(GhostAndroidSessionKind.Unavailable);
            var rawId = AndroidGameIds.Unboxed(() => session.AccountId);
            var rawToken = session.AccessToken;
            if (rawId is > 0 && !string.IsNullOrWhiteSpace(rawToken))
            {
                return new GhostAndroidSessionSnapshot(
                    GhostAndroidSessionKind.SignedIn,
                    rawId.Value.ToString(CultureInfo.InvariantCulture),
                    rawToken.Trim(),
                    "sdk"
                );
            }
            if (
                rawId is not > 0
                && string.IsNullOrWhiteSpace(rawToken)
                && _lastConfirmedAccount != null
            )
                return new GhostAndroidSessionSnapshot(GhostAndroidSessionKind.SignedOut);
            return new GhostAndroidSessionSnapshot(GhostAndroidSessionKind.Unavailable);
        }
        catch
        {
            return new GhostAndroidSessionSnapshot(GhostAndroidSessionKind.Unavailable);
        }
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
    }

    internal static string SanitizeLogToken(string? code) =>
        !string.IsNullOrWhiteSpace(code) && AllowedLogErrorCodes.Contains(code!.Trim())
            ? code.Trim()
            : "other";
}
