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

internal sealed class GhostPushDeepLinkObserver : MonoBehaviour, IGhostPushHostObserver
{
    private const float PollIntervalSeconds = 0.5f;
    private const int SignOutConfirmationPolls = 3;
    private static readonly float[] BackoffSeconds = [5f, 15f, 60f];

    private readonly GameStateProbe _gameStateProbe = new();
    private IGhostPushPlatformBridge? _bridge;
    private GhostDeepLinkReplayController? _deepLinkController;
    private GhostPushRegistrationController? _registrationController;
    private IRunContext? _runContext;
    private Func<ISavedReplayRuntime?>? _savedReplays;
    private Func<bool>? _lobbyActive;
    private CancellationTokenSource? _cts;
    private float _nextPollAt;
    private float _nextReconcileAttemptAt;
    private int _reconcileFailureCount;
    private GhostPushRegistrationScheduler? _scheduler;
    private int _consecutiveCleanNullAccountReads;
    private string? _lastConfirmedAccount;
    private bool _processingDeepLink;
    private bool _reconcilingAccount;

    public void Initialize(
        IGhostPushPlatformBridge bridge,
        GhostBattleSyncService syncService,
        ModApiSession modApiSession,
        IRunContext runContext,
        Func<ISavedReplayRuntime?> savedReplays,
        Func<bool> lobbyActive,
        string replayDirectoryPath,
        Action closeOpenPanel,
        Action<string> onBattleImported,
        Func<BppGameAuthSnapshot?>? gameAuthReader = null
    )
    {
        DisposeController();
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _runContext = runContext ?? throw new ArgumentNullException(nameof(runContext));
        _savedReplays = savedReplays ?? throw new ArgumentNullException(nameof(savedReplays));
        _lobbyActive = lobbyActive ?? throw new ArgumentNullException(nameof(lobbyActive));
        _cts = new CancellationTokenSource();
        _registrationController = new GhostPushRegistrationController(modApiSession, bridge);
        _scheduler = new GhostPushRegistrationScheduler(
            _registrationController,
            bridge,
            () => Time.unscaledTime,
            gameAuthReader ?? BppGameAuthBridge.TryRead
        );
        _deepLinkController = new GhostDeepLinkReplayController(
            syncService,
            savedReplays,
            replayDirectoryPath,
            ReadReadiness,
            onBattleImported: onBattleImported,
            beforeReplay: closeOpenPanel
        );
        _nextPollAt = 0f;
    }

    public GhostPushUiState ReadUiState() =>
        _scheduler?.ReadUiState(_lastConfirmedAccount) ?? GhostPushUiState.Unavailable;

    public bool Toggle(bool enable) => _scheduler?.Toggle(enable, _lastConfirmedAccount) == true;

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

        if (_scheduler == null)
            return;

        // Always observe account changes even while a registration/reconcile request is in flight.
        var readAccountOk = TryReadAccountId(out var currentAccount);
        if (readAccountOk)
        {
            if (!string.IsNullOrEmpty(currentAccount))
            {
                _consecutiveCleanNullAccountReads = 0;
                _lastConfirmedAccount = currentAccount;
                _scheduler.ObserveAccount(currentAccount);
            }
            else if (_lastConfirmedAccount != null)
            {
                _consecutiveCleanNullAccountReads++;
                if (_consecutiveCleanNullAccountReads >= SignOutConfirmationPolls)
                    _scheduler.ObserveAccount(null);
            }
        }
        else
        {
            _consecutiveCleanNullAccountReads = 0;
        }

        if (_reconcilingAccount || _scheduler.IsBusy)
            return;
        if (_scheduler.PendingDisable)
        {
            _ = DriveRegistrationAsync(
                _scheduler,
                readAccountOk ? currentAccount : null,
                _cts.Token
            );
            return;
        }

        // Ignore transient read exceptions so a temporary reflection hiccup never revokes a grant.
        if (!readAccountOk)
            return;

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
                if (Time.unscaledTime >= _nextReconcileAttemptAt)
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

        _ = DriveRegistrationAsync(_scheduler, currentAccount, _cts.Token);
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
        _processingDeepLink = false;
        _reconcilingAccount = false;
        _scheduler = null;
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

    private static async Task DriveRegistrationAsync(
        GhostPushRegistrationScheduler scheduler,
        string? account,
        CancellationToken ct
    )
    {
        var disabling = scheduler.PendingDisable;
        try
        {
            var result = await scheduler.TickAsync(account, ct);
            if (result is { Outcome: GhostPushRegistrationOutcome.Failed } failure)
                BppLog.WarnEvent(
                    RegistrationFailureEvent(disabling),
                    ("error", SanitizeLogToken(failure.ErrorCode))
                );
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            BppLog.WarnEvent(RegistrationFailureEvent(disabling), ("error", ex.GetType().Name));
        }
    }

    private static BppLogEvent RegistrationFailureEvent(bool disabling) =>
        disabling
            ? new BppLogEvent(
                BppLogFeatureScope.HistoryPanel,
                "history_panel.ghost_push.disable_failed"
            )
            : new BppLogEvent(
                BppLogFeatureScope.HistoryPanel,
                "history_panel.ghost_push.register_failed"
            );

    private void ScheduleReconcileBackoff(int? retryAfterSeconds)
    {
        var idx = Math.Min(_reconcileFailureCount, BackoffSeconds.Length - 1);
        _reconcileFailureCount++;
        var delay = Math.Max(BackoffSeconds[idx], retryAfterSeconds ?? 0);
        _nextReconcileAttemptAt = Time.unscaledTime + delay;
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
        var inGameRun = _runContext?.IsInGameRun == true || IsLiveInGameRunOrSpectating();
        var lobbyActive = false;
        try
        {
            lobbyActive = _lobbyActive?.Invoke() == true && !global::SceneLoader.IsTransitioning;
        }
        catch
        {
            lobbyActive = false;
        }

        var savedReplayActive = _savedReplays?.Invoke()?.HasSavedReplaySession == true;
        TryReadAccountId(out var accountId);
        return new GhostDeepLinkReadiness(
            IsInGameRun: inGameRun,
            IsLobbyActive: lobbyActive,
            HasSavedReplaySession: savedReplayActive,
            IsFullRunReplayActive: FullRunReplayGuard.IsActive,
            AccountId: accountId
        );
    }

    private bool IsLiveInGameRunOrSpectating()
    {
        try
        {
            return _gameStateProbe.ComputeIsInGameRun()
                || TournamentSpectateState.IsSpectatingOrFailClosed();
        }
        catch
        {
            return true;
        }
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
