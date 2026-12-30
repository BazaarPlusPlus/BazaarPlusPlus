#nullable enable
using BazaarPlusPlus.Core.GameAuth;

namespace BazaarPlusPlus.Game.Upload;

public sealed record UploadAuthSnapshot(string AccountId, BppGameAuthSnapshot Auth)
{
    public static UploadAuthSnapshot? Create(string? account, BppGameAuthSnapshot? auth) =>
        account == null || auth == null ? null : new(account, auth);
}

public sealed class UploadGhostSessionCache
{
    private readonly object _gate = new();
    private string? _account;
    private string? _token;
    private long _expiresAtMs;
    private long _retryAtMs;

    public void ObserveAccount(string? account)
    {
        lock (_gate)
        {
            if (_account == account)
                return;
            _account = account;
            _token = null;
            _retryAtMs = 0;
        }
    }

    public bool ShouldExchange(string account, long nowMs, out string? token)
    {
        lock (_gate)
        {
            token = account == _account && _expiresAtMs - nowMs > 300_000 ? _token : null;
            return account == _account && token == null && nowMs >= _retryAtMs;
        }
    }

    public void Store(string account, string token, long expiresAtMs)
    {
        lock (_gate)
        {
            if (account != _account)
                return;
            _token = token;
            _expiresAtMs = expiresAtMs;
            _retryAtMs = 0;
        }
    }

    public void Fail(string account, long nowMs)
    {
        lock (_gate)
        {
            if (account != _account)
                return;
            _token = null;
            _retryAtMs = nowMs + 60_000;
        }
    }
}
