#nullable enable
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.ModApi.Clients;

namespace BazaarPlusPlus.Game.HistoryPanel.Ghost;

public enum GhostPushRegistrationOutcome
{
    PlatformUnavailable,
    PermissionDenied,
    AwaitingPermission,
    TokenUnavailable,
    AlreadyUpToDate,
    Registered,
    ConflictRequiresReplace,
    Revoked,
    AlreadyDisabled,
    Failed,
}

public readonly struct GhostPushRegistrationResult
{
    private GhostPushRegistrationResult(
        GhostPushRegistrationOutcome outcome,
        string? errorCode,
        int? statusCode,
        int? retryAfterSeconds,
        Exception? diagnosticException
    )
    {
        Outcome = outcome;
        ErrorCode = errorCode;
        StatusCode = statusCode;
        RetryAfterSeconds = retryAfterSeconds;
        DiagnosticException = diagnosticException;
    }

    public GhostPushRegistrationOutcome Outcome { get; }
    public string? ErrorCode { get; }
    public int? StatusCode { get; }
    public int? RetryAfterSeconds { get; }
    public Exception? DiagnosticException { get; }

    public static GhostPushRegistrationResult Of(
        GhostPushRegistrationOutcome outcome,
        string? errorCode = null,
        int? statusCode = null,
        int? retryAfterSeconds = null,
        Exception? diagnosticException = null
    ) => new(outcome, errorCode, statusCode, retryAfterSeconds, diagnosticException);
}

public sealed class GhostPushRegistrationController
{
    private static readonly TimeSpan RenewalWindow = TimeSpan.FromDays(7);
    private readonly ModApiSession _modApiSession;
    private readonly IGhostPushPlatformBridge _bridge;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _pendingCredentialClear;
    private long _accountEpoch;
    private bool _hasExplicitAccountObservation;
    private string? _observedAccount;
    private (string InstallationId, string Generation, string RevokeSecret)? _pendingInFlightRevoke;
    private (string Account, string TokenHash)? _conflict;
    private string? _lastToken;
    private string? _lastHash;

    public bool IsAvailable => _bridge.IsAvailable;

    public GhostPushPermissionState GetPermissionState() => _bridge.GetPermissionState();

    public void RequestPermission() => _bridge.RequestPermissionAndRegister();

    public bool HasPendingRevoke => _pendingInFlightRevoke.HasValue;

    public bool NeedsMaintenance(string account) => NeedsRenewalOrTokenSync(account);

    private string TokenHash(string token)
    {
        if (token != _lastToken)
        {
            _lastHash = Sha256LowerHex(token.ToLowerInvariant());
            _lastToken = token;
        }
        return _lastHash!;
    }

    public bool HasConflict(string account) => _conflict?.Account == account;

    public bool HasActiveGrant(string account) =>
        !_pendingCredentialClear
        && _bridge.LoadStoredCredentials() is { } stored
        && stored.AccountId == account
        && stored.ExpiresAtMs > _utcNow().ToUnixTimeMilliseconds();

    public void ObserveAccount(string? account)
    {
        var normalized = string.IsNullOrWhiteSpace(account) ? null : account!.Trim();
        if (
            !_hasExplicitAccountObservation
            || !string.Equals(_observedAccount, normalized, StringComparison.Ordinal)
        )
        {
            _hasExplicitAccountObservation = true;
            _observedAccount = normalized;
            _accountEpoch++;
        }
        if (_conflict?.Account != normalized)
            _conflict = null;
    }

    private bool IsAccountChanged(long startEpoch, string expectedAccountId) =>
        _accountEpoch != startEpoch
        || (
            _hasExplicitAccountObservation
            && !string.Equals(_observedAccount, expectedAccountId, StringComparison.Ordinal)
        );

    public GhostPushRegistrationController(
        ModApiSession modApiSession,
        IGhostPushPlatformBridge bridge,
        Func<DateTimeOffset>? utcNow = null
    )
    {
        _modApiSession = modApiSession ?? throw new ArgumentNullException(nameof(modApiSession));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public bool HasPendingCredentialClear => _pendingCredentialClear;

    public bool TryFlushPendingCredentialClear()
    {
        if (!_pendingCredentialClear)
            return true;
        if (!_bridge.IsAvailable || !_bridge.ClearStoredCredentials())
            return false;
        _pendingCredentialClear = false;
        return true;
    }

    public bool NeedsRenewalOrTokenSync(string? activeAccountId)
    {
        if (
            _pendingCredentialClear
            || string.IsNullOrWhiteSpace(activeAccountId)
            || !_bridge.IsAvailable
        )
            return false;
        var stored = _bridge.LoadStoredCredentials();
        if (stored == null)
            return false;
        if (!string.Equals(stored.AccountId, activeAccountId!.Trim(), StringComparison.Ordinal))
            return false;
        if (_bridge.GetPermissionState() != GhostPushPermissionState.Authorized)
            return false;
        var rawToken = _bridge.TryGetApnsTokenHex()?.Trim();
        if (string.IsNullOrEmpty(rawToken) || !IsValidApnsTokenHex(rawToken!))
            return false;
        var tokenHash = TokenHash(rawToken!);
        if (_conflict == (stored.AccountId, tokenHash))
            return false;
        _conflict = null;
        if (!string.Equals(stored.ApnsTokenHash, tokenHash, StringComparison.Ordinal))
            return true;
        return stored.ExpiresAtMs <= _utcNow().Add(RenewalWindow).ToUnixTimeMilliseconds();
    }

    public async Task<GhostPushRegistrationResult> EnableOrRenewAsync(
        string gameAccountId,
        BppGameAuthSnapshot gameAuth,
        bool replaceExisting,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(gameAccountId))
            return GhostPushRegistrationResult.Of(
                GhostPushRegistrationOutcome.Failed,
                "game_account_id_required"
            );
        if (gameAuth == null || string.IsNullOrWhiteSpace(gameAuth.AccessToken))
            return GhostPushRegistrationResult.Of(
                GhostPushRegistrationOutcome.Failed,
                "game_auth_unavailable"
            );
        if (!_bridge.IsAvailable)
            return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.PlatformUnavailable);

        var normalizedAccountId = gameAccountId.Trim();
        var startEpoch = _accountEpoch;
        if (IsAccountChanged(startEpoch, normalizedAccountId))
            return GhostPushRegistrationResult.Of(
                GhostPushRegistrationOutcome.Revoked,
                "account_changed_in_flight"
            );

        // Preserve caller SynchronizationContext so all _bridge calls stay on Unity's main thread.
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var flushInFlight = await TryFlushPendingInFlightRevokeLockedAsync(cancellationToken);
            if (flushInFlight.HasValue)
                return flushInFlight.Value;

            if (IsAccountChanged(startEpoch, normalizedAccountId))
                return GhostPushRegistrationResult.Of(
                    GhostPushRegistrationOutcome.Revoked,
                    "account_changed_in_flight"
                );

            var permission = _bridge.GetPermissionState();
            if (permission == GhostPushPermissionState.Denied)
                return GhostPushRegistrationResult.Of(
                    GhostPushRegistrationOutcome.PermissionDenied
                );
            if (permission != GhostPushPermissionState.Authorized)
                return GhostPushRegistrationResult.Of(
                    GhostPushRegistrationOutcome.AwaitingPermission
                );

            var rawToken = _bridge.TryGetApnsTokenHex()?.Trim();
            if (string.IsNullOrEmpty(rawToken) || !IsValidApnsTokenHex(rawToken!))
                return GhostPushRegistrationResult.Of(
                    GhostPushRegistrationOutcome.TokenUnavailable
                );

            var normalizedToken = rawToken!.ToLowerInvariant();
            var tokenHash = TokenHash(normalizedToken);
            if (!replaceExisting && _conflict == (normalizedAccountId, tokenHash))
                return GhostPushRegistrationResult.Of(
                    GhostPushRegistrationOutcome.ConflictRequiresReplace
                );
            _conflict = null;
            var stored = _bridge.LoadStoredCredentials();
            var now = _utcNow();

            // Switching accounts on the same device must revoke the previous account's grant first
            // so the old account cannot keep receiving alerts on this phone or collide on installation_id.
            if (
                stored != null
                && !string.Equals(stored.AccountId, normalizedAccountId, StringComparison.Ordinal)
            )
            {
                var revoked = await _modApiSession.RevokePushByDeviceSecretAsync(
                    stored.InstallationId,
                    stored.Generation,
                    stored.RevokeSecret,
                    cancellationToken
                );
                if (!revoked.Succeeded)
                    return GhostPushRegistrationResult.Of(
                        GhostPushRegistrationOutcome.Failed,
                        revoked.ErrorCode ?? "previous_account_revoke_failed",
                        revoked.StatusCode,
                        revoked.RetryAfterSeconds,
                        revoked.DiagnosticException
                    );
                if (!_bridge.ClearStoredCredentials())
                {
                    _pendingCredentialClear = true;
                    return GhostPushRegistrationResult.Of(
                        GhostPushRegistrationOutcome.Failed,
                        "credential_clear_failed"
                    );
                }
                _pendingCredentialClear = false;
                stored = null;
            }

            if (IsAccountChanged(startEpoch, normalizedAccountId))
                return GhostPushRegistrationResult.Of(
                    GhostPushRegistrationOutcome.Revoked,
                    "account_changed_in_flight"
                );

            if (
                stored != null
                && !replaceExisting
                && string.Equals(stored.ApnsTokenHash, tokenHash, StringComparison.Ordinal)
                && stored.ExpiresAtMs > now.Add(RenewalWindow).ToUnixTimeMilliseconds()
            )
                return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.AlreadyUpToDate);

            var installationId = stored?.InstallationId ?? GenerateInstallationId();
            var revokeSecret = GenerateBase64UrlToken(32);
            var revokeHash = Sha256LowerHex(revokeSecret);

            var registered = await _modApiSession.RegisterPushAsync(
                new PushRegisterRequest(
                    gameAuth.AccessToken,
                    normalizedAccountId,
                    installationId,
                    normalizedToken,
                    revokeHash,
                    platform: gameAuth.IsSdk ? null : gameAuth.Platform,
                    flavor: gameAuth.IsSdk ? null : gameAuth.Flavor,
                    authProvider: gameAuth.IsSdk ? "sdk" : null,
                    replace: replaceExisting
                ),
                cancellationToken
            );

            if (!registered.Succeeded)
            {
                var outcome =
                    !replaceExisting
                    && registered.StatusCode == 409
                    && string.Equals(
                        registered.ErrorCode,
                        "push_device_conflict",
                        StringComparison.Ordinal
                    )
                        ? GhostPushRegistrationOutcome.ConflictRequiresReplace
                        : GhostPushRegistrationOutcome.Failed;
                if (outcome == GhostPushRegistrationOutcome.ConflictRequiresReplace)
                    _conflict = (normalizedAccountId, tokenHash);
                return GhostPushRegistrationResult.Of(
                    outcome,
                    registered.ErrorCode,
                    registered.StatusCode,
                    registered.RetryAfterSeconds,
                    registered.DiagnosticException
                );
            }

            if (IsAccountChanged(startEpoch, normalizedAccountId))
            {
                // Player signed out or switched accounts while POST /push/register was in flight:
                // never persist stale credentials; retry device-secret revoke until 204.
                PushRevokeResult compensated;
                try
                {
                    compensated = await _modApiSession.RevokePushByDeviceSecretAsync(
                        installationId,
                        registered.Generation!,
                        revokeSecret,
                        CancellationToken.None
                    );
                }
                catch (Exception ex)
                {
                    compensated = PushRevokeResult.Failure(
                        "transport_error",
                        diagnosticException: ex
                    );
                }
                if (compensated.Succeeded)
                {
                    return GhostPushRegistrationResult.Of(
                        GhostPushRegistrationOutcome.Revoked,
                        "account_changed_in_flight"
                    );
                }
                _pendingInFlightRevoke = (installationId, registered.Generation!, revokeSecret);
                return GhostPushRegistrationResult.Of(
                    GhostPushRegistrationOutcome.Failed,
                    "in_flight_revoke_failed",
                    compensated.StatusCode,
                    compensated.RetryAfterSeconds,
                    compensated.DiagnosticException
                );
            }

            var updated = new GhostPushStoredCredentials(
                installationId,
                registered.Generation!,
                revokeSecret,
                normalizedAccountId,
                tokenHash,
                registered.ExpiresAtUtc.ToUnixTimeMilliseconds(),
                registered.RegistrationVersion
            );
            if (!_bridge.SaveStoredCredentials(updated))
            {
                // Compensate so the server does not retain an unpersisted grant/secret; retain
                // in-memory retry material if DELETE also fails transiently.
                var compensatedOk = false;
                try
                {
                    var compensated = await _modApiSession.RevokePushByDeviceSecretAsync(
                        installationId,
                        registered.Generation!,
                        revokeSecret,
                        CancellationToken.None
                    );
                    compensatedOk = compensated.Succeeded;
                }
                catch { }
                if (!compensatedOk)
                    _pendingInFlightRevoke = (installationId, registered.Generation!, revokeSecret);
                return GhostPushRegistrationResult.Of(
                    GhostPushRegistrationOutcome.Failed,
                    "credential_store_failed"
                );
            }

            _pendingCredentialClear = false;
            return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.Registered);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GhostPushRegistrationResult> DisableAsync(
        CancellationToken cancellationToken,
        string? verifiedGameAccountId = null,
        BppGameAuthSnapshot? gameAuth = null
    )
    {
        if (!_bridge.IsAvailable)
            return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.PlatformUnavailable);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Device revoke already succeeded on the server; only retry local Keychain cleanup and
            // never escalate to an account-wide game-claim revoke (possibly on a different account).
            var flushedInFlight = false;
            if (_pendingInFlightRevoke.HasValue)
            {
                var flushed = await TryFlushPendingInFlightRevokeLockedAsync(cancellationToken);
                if (flushed.HasValue)
                    return flushed.Value;
                flushedInFlight = true;
            }
            if (_pendingCredentialClear)
            {
                if (!_bridge.ClearStoredCredentials())
                    return GhostPushRegistrationResult.Of(
                        GhostPushRegistrationOutcome.Failed,
                        "credential_clear_failed"
                    );
                _pendingCredentialClear = false;
                return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.Revoked);
            }

            var stored = _bridge.LoadStoredCredentials();
            if (flushedInFlight && stored == null)
                return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.Revoked);
            if (stored != null)
            {
                var revoked = await _modApiSession.RevokePushByDeviceSecretAsync(
                    stored.InstallationId,
                    stored.Generation,
                    stored.RevokeSecret,
                    cancellationToken
                );
                if (!revoked.Succeeded)
                    return GhostPushRegistrationResult.Of(
                        GhostPushRegistrationOutcome.Failed,
                        revoked.ErrorCode,
                        revoked.StatusCode,
                        revoked.RetryAfterSeconds,
                        revoked.DiagnosticException
                    );

                if (!_bridge.ClearStoredCredentials())
                {
                    _pendingCredentialClear = true;
                    return GhostPushRegistrationResult.Of(
                        GhostPushRegistrationOutcome.Failed,
                        "credential_clear_failed"
                    );
                }
                _pendingCredentialClear = false;
                return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.Revoked);
            }

            if (
                !string.IsNullOrWhiteSpace(verifiedGameAccountId)
                && gameAuth != null
                && !string.IsNullOrWhiteSpace(gameAuth.AccessToken)
            )
            {
                var claimRevoked = await _modApiSession.RevokePushByGameClaimAsync(
                    gameAuth.AccessToken,
                    verifiedGameAccountId!.Trim(),
                    gameAuth.IsSdk ? string.Empty : gameAuth.Platform,
                    gameAuth.IsSdk ? string.Empty : gameAuth.Flavor,
                    cancellationToken,
                    gameAuth.IsSdk ? "sdk" : null
                );
                if (!claimRevoked.Succeeded)
                    return GhostPushRegistrationResult.Of(
                        GhostPushRegistrationOutcome.Failed,
                        claimRevoked.ErrorCode,
                        claimRevoked.StatusCode,
                        claimRevoked.RetryAfterSeconds,
                        claimRevoked.DiagnosticException
                    );
                return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.Revoked);
            }

            return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.AlreadyDisabled);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GhostPushRegistrationResult> RevokeIfAccountChangedAsync(
        string? activeAccountId,
        CancellationToken cancellationToken
    )
    {
        if (!_bridge.IsAvailable)
            return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.PlatformUnavailable);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_pendingInFlightRevoke.HasValue)
            {
                var flushed = await TryFlushPendingInFlightRevokeLockedAsync(cancellationToken);
                if (flushed.HasValue)
                    return flushed.Value;
            }
            if (_pendingCredentialClear)
            {
                if (!_bridge.ClearStoredCredentials())
                    return GhostPushRegistrationResult.Of(
                        GhostPushRegistrationOutcome.Failed,
                        "credential_clear_failed"
                    );
                _pendingCredentialClear = false;
                return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.Revoked);
            }

            var stored = _bridge.LoadStoredCredentials();
            if (stored == null)
                return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.AlreadyDisabled);

            var normalizedActive = string.IsNullOrWhiteSpace(activeAccountId)
                ? null
                : activeAccountId!.Trim();
            if (
                normalizedActive != null
                && string.Equals(stored.AccountId, normalizedActive, StringComparison.Ordinal)
            )
                return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.AlreadyUpToDate);

            var revoked = await _modApiSession.RevokePushByDeviceSecretAsync(
                stored.InstallationId,
                stored.Generation,
                stored.RevokeSecret,
                cancellationToken
            );
            if (!revoked.Succeeded)
                return GhostPushRegistrationResult.Of(
                    GhostPushRegistrationOutcome.Failed,
                    revoked.ErrorCode,
                    revoked.StatusCode,
                    revoked.RetryAfterSeconds,
                    revoked.DiagnosticException
                );

            if (!_bridge.ClearStoredCredentials())
            {
                _pendingCredentialClear = true;
                return GhostPushRegistrationResult.Of(
                    GhostPushRegistrationOutcome.Failed,
                    "credential_clear_failed"
                );
            }
            _pendingCredentialClear = false;
            return GhostPushRegistrationResult.Of(GhostPushRegistrationOutcome.Revoked);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<GhostPushRegistrationResult?> TryFlushPendingInFlightRevokeLockedAsync(
        CancellationToken cancellationToken
    )
    {
        if (!_pendingInFlightRevoke.HasValue)
            return null;
        var pending = _pendingInFlightRevoke.Value;
        var revoked = await _modApiSession.RevokePushByDeviceSecretAsync(
            pending.InstallationId,
            pending.Generation,
            pending.RevokeSecret,
            cancellationToken
        );
        if (!revoked.Succeeded)
            return GhostPushRegistrationResult.Of(
                GhostPushRegistrationOutcome.Failed,
                "in_flight_revoke_failed",
                revoked.StatusCode,
                revoked.RetryAfterSeconds,
                revoked.DiagnosticException
            );
        _pendingInFlightRevoke = null;
        return null;
    }

    internal static bool IsValidApnsTokenHex(string token)
    {
        if (token.Length is < 64 or > 256 || token.Length % 2 != 0)
            return false;
        foreach (var ch in token)
        {
            var hex = ch is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
            if (!hex)
                return false;
        }
        return true;
    }

    internal static string Sha256LowerHex(string value)
    {
        using var sha256 = SHA256.Create();
        var hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(value));
        var sb = new StringBuilder(hash.Length * 2);
        foreach (var b in hash)
            sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    // Server identifier schema requires leading [A-Za-z0-9]; prefixing 'i' avoids leading '-'/'_'.
    internal static string GenerateInstallationId() => "i" + GenerateBase64UrlToken(16);

    internal static string GenerateBase64UrlToken(int byteLength)
    {
        var bytes = new byte[byteLength];
        using (var rng = RandomNumberGenerator.Create())
            rng.GetBytes(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
