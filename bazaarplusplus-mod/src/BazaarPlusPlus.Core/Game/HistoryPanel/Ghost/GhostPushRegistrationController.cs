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
    private (string Account, string TokenHash)? _conflict;
    private string? _lastToken;
    private string? _lastHash;

    private string TokenHash(string token)
    {
        if (token != _lastToken)
        {
            _lastHash = Sha256LowerHex(token.ToLowerInvariant());
            _lastToken = token;
        }
        return _lastHash!;
    }

    internal bool HasConflict(string account) => _conflict?.Account == account;

    internal bool HasActiveGrant(string account) =>
        !_pendingCredentialClear
        && _bridge.LoadStoredCredentials() is { } stored
        && stored.AccountId == account
        && stored.ExpiresAtMs > _utcNow().ToUnixTimeMilliseconds();

    public void ObserveAccount(string? account)
    {
        if (_conflict?.Account != account)
            _conflict = null;
    }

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

        // Preserve caller SynchronizationContext so all _bridge calls stay on Unity's main thread.
        await _gate.WaitAsync(cancellationToken);
        try
        {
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
            var normalizedAccountId = gameAccountId.Trim();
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
                // Compensate best-effort so the server does not retain an unpersisted grant/secret.
                try
                {
                    await _modApiSession.RevokePushByDeviceSecretAsync(
                        installationId,
                        registered.Generation!,
                        revokeSecret,
                        CancellationToken.None
                    );
                }
                catch { }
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
            var stored = _bridge.LoadStoredCredentials();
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
