#nullable enable
using BazaarPlusPlus.Core.GameAuth;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public enum GhostPushUiState
{
    Unavailable,
    SignInRequired,
    Enabling,
    Disabling,
    ConflictOtherDevice,
    PermissionDenied,
    Enabled,
    Disabled,
    TrayOfflineEnabled,
    TrayOfflineDisabled,
}

public sealed class GhostPushRegistrationScheduler
{
    private static readonly float[] BackoffSeconds = [5f, 15f, 60f];
    private readonly GhostPushRegistrationController _driver;
    private readonly Func<float> _clock;
    private readonly Func<BppGameAuthSnapshot?> _readAuth;
    private long _enableRequestGeneration;
    private bool _pendingEnable;
    private bool _pendingEnableReplace;
    private string? _pendingEnableAccount;
    private bool _pendingDisable;
    private string? _pendingDisableAccount;
    private bool _pendingDisableAllowGameClaim;
    private bool _busy;
    private int _failures;
    private float _nextAttempt;
    private float _waitUntil;
    private bool _disabling;

    public GhostPushRegistrationScheduler(
        GhostPushRegistrationController driver,
        Func<float> clock,
        Func<BppGameAuthSnapshot?> readAuth
    )
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _readAuth = readAuth ?? throw new ArgumentNullException(nameof(readAuth));
    }

    public GhostPushRegistrationScheduler(
        GhostPushRegistrationController controller,
        IGhostPushPlatformBridge bridge,
        Func<float> clock,
        Func<BppGameAuthSnapshot?> readAuth
    )
        : this(controller, clock, readAuth)
    {
        _ = bridge ?? throw new ArgumentNullException(nameof(bridge));
    }

    public bool IsBusy => _busy;

    public bool HasExplicitPendingDisable => _pendingDisable || (_busy && _disabling);

    public bool PendingDisable =>
        _pendingDisable || (_busy && _disabling) || _driver.HasPendingRevoke;

    public GhostPushUiState ReadUiState(string? currentAccount)
    {
        if (!_driver.IsAvailable)
            return GhostPushUiState.Unavailable;
        if (_pendingEnable)
            return GhostPushUiState.Enabling;
        if (_pendingDisable || (_busy && _disabling) || _driver.HasPendingRevoke)
            return GhostPushUiState.Disabling;
        if (string.IsNullOrWhiteSpace(currentAccount))
            return GhostPushUiState.SignInRequired;
        var account = currentAccount.Trim();
        if (_driver.HasConflict(account))
            return GhostPushUiState.ConflictOtherDevice;
        if (_driver.HasActiveGrant(account))
            return GhostPushUiState.Enabled;
        return _driver.GetPermissionState() == GhostPushPermissionState.Denied
            ? GhostPushUiState.PermissionDenied
            : GhostPushUiState.Disabled;
    }

    public bool Toggle(bool enable, string? currentAccount) =>
        enable
            ? RequestEnable(
                replaceExisting: ReadUiState(currentAccount)
                    == GhostPushUiState.ConflictOtherDevice,
                account: currentAccount
            )
            : RequestDisable(currentAccount);

    public void ObserveAccount(string? account)
    {
        var normalized = NormalizeAccount(account);
        _driver.ObserveAccount(normalized);
        if (
            _pendingEnable
            && _pendingEnableAccount != null
            && !string.Equals(_pendingEnableAccount, normalized, StringComparison.Ordinal)
        )
        {
            _enableRequestGeneration++;
            _pendingEnable = _pendingEnableReplace = false;
            _pendingEnableAccount = null;
        }
        if (
            _pendingDisable
            && _pendingDisableAccount != null
            && !string.Equals(_pendingDisableAccount, normalized, StringComparison.Ordinal)
        )
        {
            // Never carry Account A's game-claim disable intent across to Account B.
            _pendingDisableAccount = null;
            _pendingDisableAllowGameClaim = false;
            if (!_driver.HasPendingRevoke)
                _pendingDisable = false;
        }
    }

    public bool RequestEnable(bool replaceExisting, string? account = null)
    {
        if (!_driver.IsAvailable)
            return false;
        _enableRequestGeneration++;
        _pendingDisable = false;
        _pendingDisableAccount = null;
        _pendingDisableAllowGameClaim = false;
        _pendingEnable = true;
        _pendingEnableReplace = replaceExisting;
        _pendingEnableAccount = NormalizeAccount(account);
        _failures = 0;
        _nextAttempt = 0;
        _waitUntil = _clock() + 60f;
        if (_driver.GetPermissionState() == GhostPushPermissionState.Unknown)
            _driver.RequestPermission();
        return true;
    }

    public bool RequestDisable(string? account = null)
    {
        if (!_driver.IsAvailable)
            return false;
        var normalized = NormalizeAccount(account);
        _enableRequestGeneration++;
        _pendingEnable = _pendingEnableReplace = false;
        _pendingEnableAccount = null;
        _pendingDisable = true;
        _pendingDisableAccount = normalized;
        // Only permit game-claim fallback if there is no active/pending local device grant right now.
        _pendingDisableAllowGameClaim =
            !_driver.HasPendingRevoke
            && (normalized == null || !_driver.HasActiveGrant(normalized));
        _nextAttempt = 0;
        _failures = 0;
        return true;
    }

    public async ValueTask<GhostPushRegistrationResult?> TickAsync(
        string? account,
        CancellationToken ct
    )
    {
        var normalizedAccount = NormalizeAccount(account);
        // Only cancel on a confirmed different signed-in account here; transient empty reads are
        // ignored until confirmed sign-out reaches ObserveAccount(null).
        if (
            _pendingEnable
            && _pendingEnableAccount != null
            && normalizedAccount != null
            && !string.Equals(_pendingEnableAccount, normalizedAccount, StringComparison.Ordinal)
        )
        {
            _enableRequestGeneration++;
            _pendingEnable = _pendingEnableReplace = false;
            _pendingEnableAccount = null;
        }

        if (_pendingEnable && _clock() >= _waitUntil)
        {
            _pendingEnable = _pendingEnableReplace = false;
            _pendingEnableAccount = null;
        }

        if (_busy || _clock() < _nextAttempt)
            return null;

        var mustDisable = _pendingDisable || (!_pendingEnable && _driver.HasPendingRevoke);
        if (
            !mustDisable
            && (
                string.IsNullOrEmpty(normalizedAccount)
                || (!_pendingEnable && !_driver.NeedsMaintenance(normalizedAccount!))
            )
        )
            return null;

        var generation = _enableRequestGeneration;
        var initiatedDisableAccount = _pendingDisableAccount;
        var allowGameClaimForThisDisable =
            _pendingDisable
            && _pendingDisableAllowGameClaim
            && !_driver.HasPendingRevoke
            && (
                initiatedDisableAccount == null
                || string.Equals(
                    initiatedDisableAccount,
                    normalizedAccount,
                    StringComparison.Ordinal
                )
            );
        _busy = true;
        _disabling = mustDisable;
        try
        {
            var auth = _readAuth();
            GhostPushRegistrationResult result;
            if (mustDisable)
            {
                _pendingDisable = false;
                result = await _driver.DisableAsync(
                    ct,
                    allowGameClaimForThisDisable ? normalizedAccount : null,
                    allowGameClaimForThisDisable ? auth : null
                );
            }
            else
            {
                if (auth == null || string.IsNullOrWhiteSpace(auth.AccessToken))
                    return null;
                result = await _driver.EnableOrRenewAsync(
                    normalizedAccount!,
                    auth,
                    _pendingEnableReplace,
                    ct
                );
            }

            // The HTTP response still owns its credentials, but only the latest intent owns the queue.
            if (generation != _enableRequestGeneration)
                return result;
            switch (result.Outcome)
            {
                case GhostPushRegistrationOutcome.AwaitingPermission:
                case GhostPushRegistrationOutcome.TokenUnavailable:
                    _nextAttempt = _clock() + 2f;
                    break;
                case GhostPushRegistrationOutcome.Failed:
                    if (
                        mustDisable
                        && !string.Equals(
                            result.ErrorCode,
                            "credential_clear_failed",
                            StringComparison.Ordinal
                        )
                        && !string.Equals(result.ErrorCode, "stale_state", StringComparison.Ordinal)
                    )
                    {
                        _pendingDisable = true;
                        _pendingDisableAccount = initiatedDisableAccount;
                        // Once a device grant entered pending_revoke, retries must never escalate to game-claim.
                        if (_driver.HasPendingRevoke)
                            _pendingDisableAllowGameClaim = false;
                    }
                    else if (
                        mustDisable
                        && string.Equals(result.ErrorCode, "stale_state", StringComparison.Ordinal)
                    )
                    {
                        _pendingDisable = false;
                        _pendingDisableAccount = null;
                        _pendingDisableAllowGameClaim = false;
                    }
                    Backoff(result.RetryAfterSeconds);
                    break;
                default:
                    _pendingEnable = _pendingEnableReplace = _pendingDisable = false;
                    _pendingEnableAccount = null;
                    _pendingDisableAccount = null;
                    _pendingDisableAllowGameClaim = false;
                    _failures = 0;
                    _nextAttempt = 0;
                    break;
            }
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (generation == _enableRequestGeneration)
            {
                if (mustDisable)
                {
                    _pendingDisable = true;
                    _pendingDisableAccount = initiatedDisableAccount;
                    if (_driver.HasPendingRevoke)
                        _pendingDisableAllowGameClaim = false;
                }
                Backoff(null);
            }
            throw;
        }
        finally
        {
            _busy = false;
            _disabling = false;
        }
    }

    private void Backoff(int? retryAfter)
    {
        var delay = BackoffSeconds[Math.Min(_failures++, BackoffSeconds.Length - 1)];
        _nextAttempt = _clock() + Math.Max(delay, retryAfter ?? 0);
    }

    private static string? NormalizeAccount(string? account) =>
        string.IsNullOrWhiteSpace(account) ? null : account!.Trim();
}
