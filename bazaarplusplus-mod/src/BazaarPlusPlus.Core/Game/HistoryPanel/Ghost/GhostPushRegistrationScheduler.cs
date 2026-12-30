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
}

public sealed class GhostPushRegistrationScheduler(
    GhostPushRegistrationController controller,
    IGhostPushPlatformBridge bridge,
    Func<float> clock,
    Func<BppGameAuthSnapshot?> readAuth
)
{
    private static readonly float[] BackoffSeconds = [5f, 15f, 60f];
    private long _enableRequestGeneration;
    private bool _pendingEnable;
    private bool _pendingEnableReplace;
    private bool _pendingDisable;
    private bool _busy;
    private int _failures;
    private float _nextAttempt;
    private float _waitUntil;

    private bool _disabling;

    public GhostPushUiState ReadUiState(string? currentAccount)
    {
        if (!bridge.IsAvailable)
            return GhostPushUiState.Unavailable;
        if (_pendingEnable)
            return GhostPushUiState.Enabling;
        if (_pendingDisable || (_busy && _disabling))
            return GhostPushUiState.Disabling;
        if (string.IsNullOrWhiteSpace(currentAccount))
            return GhostPushUiState.SignInRequired;
        var account = currentAccount.Trim();
        if (controller.HasConflict(account))
            return GhostPushUiState.ConflictOtherDevice;
        if (controller.HasActiveGrant(account))
            return GhostPushUiState.Enabled;
        return bridge.GetPermissionState() == GhostPushPermissionState.Denied
            ? GhostPushUiState.PermissionDenied
            : GhostPushUiState.Disabled;
    }

    public bool Toggle(bool enable, string? currentAccount) =>
        enable
            ? RequestEnable(
                replaceExisting: ReadUiState(currentAccount) == GhostPushUiState.ConflictOtherDevice
            )
            : RequestDisable();

    public bool PendingDisable => _pendingDisable;

    public bool RequestEnable(bool replaceExisting)
    {
        if (!bridge.IsAvailable)
            return false;
        _enableRequestGeneration++;
        _pendingDisable = false;
        _pendingEnable = true;
        _pendingEnableReplace = replaceExisting;
        _failures = 0;
        _nextAttempt = 0;
        _waitUntil = clock() + 60f;
        if (bridge.GetPermissionState() == GhostPushPermissionState.Unknown)
            bridge.RequestPermissionAndRegister();
        return true;
    }

    public bool RequestDisable()
    {
        if (!bridge.IsAvailable)
            return false;
        _enableRequestGeneration++;
        _pendingEnable = _pendingEnableReplace = false;
        _pendingDisable = true;
        _nextAttempt = 0;
        _failures = 0;
        return true;
    }

    public async ValueTask<GhostPushRegistrationResult?> TickAsync(
        string? account,
        CancellationToken ct
    )
    {
        if (_busy || clock() < _nextAttempt)
            return null;
        if (_pendingEnable && clock() >= _waitUntil)
            _pendingEnable = _pendingEnableReplace = false;
        if (
            !_pendingDisable
            && (
                string.IsNullOrEmpty(account)
                || (!_pendingEnable && !controller.NeedsRenewalOrTokenSync(account))
            )
        )
            return null;

        var generation = _enableRequestGeneration;
        _busy = true;
        _disabling = _pendingDisable;
        try
        {
            var auth = readAuth();
            GhostPushRegistrationResult result;
            if (_pendingDisable)
            {
                _pendingDisable = false;
                result = await controller.DisableAsync(ct, account, auth);
            }
            else
            {
                if (auth == null || string.IsNullOrWhiteSpace(auth.AccessToken))
                    return null;
                result = await controller.EnableOrRenewAsync(
                    account!,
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
                    _nextAttempt = clock() + 2f;
                    break;
                case GhostPushRegistrationOutcome.Failed:
                    Backoff(result.RetryAfterSeconds);
                    break;
                default:
                    _pendingEnable = _pendingEnableReplace = _pendingDisable = false;
                    _failures = 0;
                    _nextAttempt = 0;
                    break;
            }
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (generation == _enableRequestGeneration)
                Backoff(null);
            throw;
        }
        finally
        {
            _busy = false;
        }
    }

    private void Backoff(int? retryAfter)
    {
        var delay = BackoffSeconds[Math.Min(_failures++, BackoffSeconds.Length - 1)];
        _nextAttempt = clock() + Math.Max(delay, retryAfter ?? 0);
    }
}
