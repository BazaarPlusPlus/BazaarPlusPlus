#nullable enable
using System.Text;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Host.Ios;

internal sealed class IosPushCredentialCache
{
    public bool Loaded { get; private set; }
    public GhostPushStoredCredentials? Value { get; private set; }

    public GhostPushStoredCredentials? Store(GhostPushStoredCredentials? credentials)
    {
        Loaded = true;
        return Value = credentials;
    }

    public GhostPushStoredCredentials? ApplyRead(byte[] buffer, int written)
    {
        if (written < 0 || written > buffer.Length)
            return null;
        if (written == 0)
            return Store(null);
        var json = Encoding.UTF8.GetString(buffer, 0, written);
        try
        {
            var obj = JObject.Parse(json);
            var installationId = obj.Value<string>("installation_id");
            var generation = obj.Value<string>("generation");
            var revokeSecret = obj.Value<string>("revoke_secret");
            var accountId = obj.Value<string>("account_id");
            var tokenHash = obj.Value<string>("apns_token_hash");
            var expiresAtMs = obj.Value<long?>("expires_at_ms");
            var version = obj.Value<int?>("registration_version");
            if (
                string.IsNullOrWhiteSpace(installationId)
                || string.IsNullOrWhiteSpace(generation)
                || string.IsNullOrWhiteSpace(revokeSecret)
                || string.IsNullOrWhiteSpace(accountId)
                || string.IsNullOrWhiteSpace(tokenHash)
                || !expiresAtMs.HasValue
                || !version.HasValue
            )
            {
                return Store(null);
            }
            return Store(
                new GhostPushStoredCredentials(
                    installationId!,
                    generation!,
                    revokeSecret!,
                    accountId!,
                    tokenHash!,
                    expiresAtMs.Value,
                    version.Value
                )
            );
        }
        catch
        {
            return Store(null);
        }
    }
}
