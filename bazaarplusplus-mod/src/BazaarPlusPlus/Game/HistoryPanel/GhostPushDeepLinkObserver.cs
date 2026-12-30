#nullable enable
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.ModApi.Clients;
using UnityEngine;

namespace BazaarPlusPlus.Game.HistoryPanel;

internal sealed class GhostPushDeepLinkObserver : MonoBehaviour
{
    private const float PollIntervalSeconds = 0.5f;
    private const int SignOutConfirmationPolls = 3;
    private static readonly float[] BackoffSeconds = [5f, 15f, 60f];

    private IGhostPushPlatformBridge? _bridge;
    private GhostDeepLinkReplayController? _deepLinkController;
    private GhostPushRegistrationController? _registrationController;
    private IRunContext? _runContext;
    private Func<ISavedReplayRuntime?>? _savedReplays;
    private Func<bool>? _lobbyActive;
    private Func<BppGameAuthSnapshot?>? _gameAuthReader;
    private CancellationTokenSource? _cts;
    private float _nextPollAt;
    private float _nextReconcileAttemptAt;
    private int _reconcileFailureCount;
    private float _nextRegistrationAttemptAt;
    private int _registrationFailureCount;
    private int _consecutiveCleanNullAccountReads;
    private string? _lastConfirmedAccount;
    private bool _pendingEnable;
    private bool _pendingEnableReplace;
    private bool _processingDeepLink;
    private bool _reconcilingAccount;
    private bool _updatingRegistration;

    public void Initialize(
        IGhostPushPlatformBridge bridge,
        GhostBattleSyncService syncService,
        ModApiSession modApiSession,
        IRunContext runContext,
        Func<ISavedReplayRuntime?> savedReplays,
        Func<bool> lobbyActive,
        string replayDirectoryPath,
        Func<BppGameAuthSnapshot?>? gameAuthReader = null
    )
    {
        DisposeController();
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _runContext = runContext ?? throw new ArgumentNullException(nameof(runContext));
        _savedReplays = savedReplays ?? throw new ArgumentNullException(nameof(savedReplays));
        _lobbyActive = lobbyActive ?? throw new ArgumentNullException(nameof(lobbyActive));
        _gameAuthReader = gameAuthReader ?? BppGameAuthBridge.TryRead;
        _cts = new CancellationTokenSource();
        _registrationController = new GhostPushRegistrationController(modApiSession, bridge);
        _deepLinkController = new GhostDeepLinkReplayController(
            syncService,
            savedReplays,
            replayDirectoryPath,
            ReadReadiness
        );
        _nextPollAt = 0f;
    }

    public bool RequestEnable(bool replaceExisting = false)
    {
        if (_bridge == null || !_bridge.IsAvailable)
            return false;
        _pendingEnable = true;
        _pendingEnableReplace = replaceExisting;
        _registrationFailureCount = 0;
        _nextRegistrationAttemptAt = 0f;
        if (_bridge.GetPermissionState() == GhostPushPermissionState.Unknown)
            _bridge.RequestPermissionAndRegister();
        return true;
    }

    public bool RequestDisable()
    {
        if (_bridge == null || _registrationController == null || _cts == null)
            return false;
        _pendingEnable = false;
        _pendingEnableReplace = false;
        if (_updatingRegistration || !_bridge.IsAvailable)
            return false;
        TryReadAccountId(out var currentAccount);
        var gameAuth = _gameAuthReader?.Invoke();
        _ = DisablePushAsync(currentAccount, gameAuth, _cts.Token);
        return true;
    }

    private void Update()
    {
        if (_bridge == null || _deepLinkController == null || _cts == null)
            return;
        if (Time.unscaledTime < _nextPollAt)
            return;
        _nextPollAt = Time.unscaledTime + PollIntervalSeconds;

        if (!_bridge.IsAvailable)
            return;

        var pending = _bridge.TryDequeuePendingLocator();
        if (!string.IsNullOrEmpty(pending))
            _deepLinkController.EnqueueLocator(pending);

        DriveAccountReconcileAndRenewal();

        if (!_processingDeepLink && _deepLinkController.HasPendingLocator)
            _ = ProcessPendingDeepLinkAsync(_cts.Token);
    }

    private void DriveAccountReconcileAndRenewal()
    {
        if (_bridge == null || _registrationController == null || _cts == null)
            return;

        if (
            _registrationController.HasPendingCredentialClear
            && !_registrationController.TryFlushPendingCredentialClear()
        )
            return;

        // Ignore transient read exceptions so a temporary reflection hiccup never revokes a grant.
        if (!TryReadAccountId(out var currentAccount))
            return;

        if (!string.IsNullOrEmpty(currentAccount))
        {
            _consecutiveCleanNullAccountReads = 0;
            _lastConfirmedAccount = currentAccount;
        }
        else if (_lastConfirmedAccount != null)
        {
            _consecutiveCleanNullAccountReads++;
        }

        var stored = _bridge.LoadStoredCredentials();
        if (stored != null)
        {
            var accountMismatch =
                !string.IsNullOrEmpty(currentAccount)
                && !string.Equals(stored.AccountId, currentAccount, StringComparison.Ordinal);
            var confirmedSignOut =
                string.IsNullOrEmpty(currentAccount)
                && _lastConfirmedAccount != null
                && _consecutiveCleanNullAccountReads >= SignOutConfirmationPolls;

            if (accountMismatch || confirmedSignOut)
            {
                if (!_reconcilingAccount && Time.unscaledTime >= _nextReconcileAttemptAt)
                    _ = ReconcileAccountChangeAsync(currentAccount, _cts.Token);
                return;
            }
        }
        else if (
            string.IsNullOrEmpty(currentAccount)
            && _consecutiveCleanNullAccountReads >= SignOutConfirmationPolls
        )
        {
            _lastConfirmedAccount = null;
        }

        if (
            string.IsNullOrEmpty(currentAccount)
            || _reconcilingAccount
            || _updatingRegistration
            || Time.unscaledTime < _nextRegistrationAttemptAt
        )
            return;

        var shouldRenew = _registrationController.NeedsRenewalOrTokenSync(currentAccount);
        if (!_pendingEnable && !shouldRenew)
            return;

        var gameAuth = _gameAuthReader?.Invoke();
        if (gameAuth == null || string.IsNullOrWhiteSpace(gameAuth.AccessToken))
            return;

        var replace = _pendingEnable && _pendingEnableReplace;
        _ = DriveEnableOrRenewAsync(currentAccount!, gameAuth, replace, _cts.Token);
    }

    private void OnDestroy() => DisposeController();

    private void DisposeController()
    {
        try
        {
            _cts?.Cancel();
        }
        catch { }
        _cts?.Dispose();
        _cts = null;
        _deepLinkController = null;
        _registrationController = null;
        _bridge = null;
        _gameAuthReader = null;
        _processingDeepLink = false;
        _reconcilingAccount = false;
        _updatingRegistration = false;
        _pendingEnable = false;
        _pendingEnableReplace = false;
    }

    private async Task ReconcileAccountChangeAsync(string? accountId, CancellationToken ct)
    {
        if (_registrationController == null)
            return;
        _reconcilingAccount = true;
        try
        {
            var result = await _registrationController.RevokeIfAccountChangedAsync(accountId, ct);
            if (
                result.Outcome
                is GhostPushRegistrationOutcome.Revoked
                    or GhostPushRegistrationOutcome.AlreadyDisabled
                    or GhostPushRegistrationOutcome.AlreadyUpToDate
            )
            {
                _reconcileFailureCount = 0;
                _nextReconcileAttemptAt = 0f;
                if (string.IsNullOrEmpty(accountId))
                    _lastConfirmedAccount = null;
            }
            else if (result.Outcome == GhostPushRegistrationOutcome.Failed)
            {
                ScheduleReconcileBackoff(result.RetryAfterSeconds);
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.HistoryPanel,
                        "history_panel.ghost_push.account_reconcile_failed"
                    ),
                    ("error", SanitizeLogToken(result.ErrorCode))
                );
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ScheduleReconcileBackoff(null);
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.HistoryPanel,
                    "history_panel.ghost_push.account_reconcile_failed"
                ),
                ("error", ex.GetType().Name)
            );
        }
        finally
        {
            _reconcilingAccount = false;
        }
    }

    private async Task DriveEnableOrRenewAsync(
        string accountId,
        BppGameAuthSnapshot gameAuth,
        bool replaceExisting,
        CancellationToken ct
    )
    {
        if (_registrationController == null)
            return;
        _updatingRegistration = true;
        try
        {
            var result = await _registrationController.EnableOrRenewAsync(
                accountId,
                gameAuth,
                replaceExisting,
                ct
            );
            switch (result.Outcome)
            {
                case GhostPushRegistrationOutcome.Registered:
                case GhostPushRegistrationOutcome.AlreadyUpToDate:
                    _pendingEnable = false;
                    _pendingEnableReplace = false;
                    _registrationFailureCount = 0;
                    _nextRegistrationAttemptAt = 0f;
                    break;
                case GhostPushRegistrationOutcome.PermissionDenied:
                case GhostPushRegistrationOutcome.ConflictRequiresReplace:
                case GhostPushRegistrationOutcome.PlatformUnavailable:
                    _pendingEnable = false;
                    _pendingEnableReplace = false;
                    ScheduleRegistrationBackoff(60);
                    break;
                case GhostPushRegistrationOutcome.TokenUnavailable:
                    // Wait for iOS APNs token callback without escalating error count.
                    _nextRegistrationAttemptAt = Time.unscaledTime + 2f;
                    break;
                case GhostPushRegistrationOutcome.Failed:
                    ScheduleRegistrationBackoff(result.RetryAfterSeconds);
                    BppLog.WarnEvent(
                        new BppLogEvent(
                            BppLogFeatureScope.HistoryPanel,
                            "history_panel.ghost_push.register_failed"
                        ),
                        ("error", SanitizeLogToken(result.ErrorCode))
                    );
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ScheduleRegistrationBackoff(null);
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.HistoryPanel,
                    "history_panel.ghost_push.register_failed"
                ),
                ("error", ex.GetType().Name)
            );
        }
        finally
        {
            _updatingRegistration = false;
        }
    }

    private async Task DisablePushAsync(
        string? accountId,
        BppGameAuthSnapshot? gameAuth,
        CancellationToken ct
    )
    {
        if (_registrationController == null)
            return;
        _updatingRegistration = true;
        try
        {
            var result = await _registrationController.DisableAsync(ct, accountId, gameAuth);
            if (result.Outcome == GhostPushRegistrationOutcome.Failed)
            {
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.HistoryPanel,
                        "history_panel.ghost_push.disable_failed"
                    ),
                    ("error", SanitizeLogToken(result.ErrorCode))
                );
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.HistoryPanel,
                    "history_panel.ghost_push.disable_failed"
                ),
                ("error", ex.GetType().Name)
            );
        }
        finally
        {
            _updatingRegistration = false;
        }
    }

    private void ScheduleReconcileBackoff(int? retryAfterSeconds)
    {
        var idx = Math.Min(_reconcileFailureCount, BackoffSeconds.Length - 1);
        _reconcileFailureCount++;
        var delay = Math.Max(BackoffSeconds[idx], retryAfterSeconds ?? 0);
        _nextReconcileAttemptAt = Time.unscaledTime + delay;
    }

    private void ScheduleRegistrationBackoff(int? retryAfterSeconds)
    {
        var idx = Math.Min(_registrationFailureCount, BackoffSeconds.Length - 1);
        _registrationFailureCount++;
        var delay = Math.Max(BackoffSeconds[idx], retryAfterSeconds ?? 0);
        _nextRegistrationAttemptAt = Time.unscaledTime + delay;
    }

    private async Task ProcessPendingDeepLinkAsync(CancellationToken ct)
    {
        if (_deepLinkController == null)
            return;
        _processingDeepLink = true;
        try
        {
            var result = await _deepLinkController.TryProcessPendingAsync(ct);
            if (result.Outcome == GhostDeepLinkOutcome.Launched)
            {
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.HistoryPanel,
                        "history_panel.ghost_deeplink.launched"
                    )
                );
            }
            else if (
                result.Outcome
                is GhostDeepLinkOutcome.ResolveFailed
                    or GhostDeepLinkOutcome.DownloadFailed
                    or GhostDeepLinkOutcome.ReplayRejected
            )
            {
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.HistoryPanel,
                        "history_panel.ghost_deeplink.failed"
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
                new BppLogEvent(
                    BppLogFeatureScope.HistoryPanel,
                    "history_panel.ghost_deeplink.failed"
                ),
                ("error", ex.GetType().Name)
            );
        }
        finally
        {
            _processingDeepLink = false;
        }
    }

    private GhostDeepLinkReadiness ReadReadiness()
    {
        var hasActiveRun = false;
        try
        {
            hasActiveRun = TheBazaar.Data.HasActiveRun;
        }
        catch
        {
            hasActiveRun = true;
        }

        var lobbyActive = false;
        try
        {
            lobbyActive = _lobbyActive?.Invoke() == true;
        }
        catch
        {
            lobbyActive = false;
        }

        var savedReplayActive = _savedReplays?.Invoke()?.HasSavedReplaySession == true;
        TryReadAccountId(out var accountId);
        return new GhostDeepLinkReadiness(
            IsInGameRun: _runContext?.IsInGameRun == true,
            HasActiveRun: hasActiveRun,
            IsLobbyActive: lobbyActive,
            HasSavedReplaySession: savedReplayActive,
            IsFullRunReplayActive: FullRunReplayGuard.IsActive,
            AccountId: accountId
        );
    }

    private static bool TryReadAccountId(out string? accountId)
    {
        try
        {
            var raw = BppClientCacheBridge.TryGetProfileAccountId()?.Trim();
            accountId = string.IsNullOrEmpty(raw) ? null : raw;
            return true;
        }
        catch
        {
            accountId = null;
            return false;
        }
    }

    private static string SanitizeLogToken(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code!.Length > 64)
            return "unknown";
        foreach (var ch in code)
        {
            var ok = ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_';
            if (!ok)
                return "unknown";
        }
        return code;
    }
}
