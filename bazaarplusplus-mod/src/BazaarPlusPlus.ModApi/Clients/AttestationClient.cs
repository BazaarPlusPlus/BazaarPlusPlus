using System.Text;
using BazaarPlusPlus.ModApi.Http;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.ModApi.Clients;

internal sealed class AttestationClient(
    HttpClient http,
    ModApiRoutes routes,
    IClientAttestationSigner signer,
    string platform,
    string version
)
{
    public async Task<JObject?> TryCreateProofAsync(
        string accountId,
        CancellationToken cancellationToken
    )
    {
        try
        {
            if (!await Task.Run(() => signer.IsAvailable, cancellationToken).ConfigureAwait(false))
                return null;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var payload = new JObject();
            if (!string.IsNullOrWhiteSpace(platform))
                payload["platform"] = platform;
            if (!string.IsNullOrWhiteSpace(version))
                payload["version"] = version;
            using var request = new HttpRequestMessage(HttpMethod.Post, routes.AttestationChallenge)
            {
                Content = new StringContent(
                    payload.ToString(Formatting.None),
                    Encoding.UTF8,
                    "application/json"
                ),
            };
            using var response = await http.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token
                )
                .ConfigureAwait(false);
            if ((int)response.StatusCode != 200)
                return null;
            var parsed = await ModApiResponse
                .ReadAsync(response, ModApiBodyReadPolicy.Json, timeout.Token)
                .ConfigureAwait(false);
            if (!parsed.IsSuccess)
                return null;
            var body = JObject.Parse(parsed.Body);
            if (
                body["challenge_id"]?.Type != JTokenType.String
                || body["nonce"]?.Type != JTokenType.String
                || string.IsNullOrWhiteSpace((string?)body["challenge_id"])
                || string.IsNullOrWhiteSpace((string?)body["nonce"])
                || body["expires_at_ms"]?.Type != JTokenType.Integer
                || body["server_time_ms"]?.Type != JTokenType.Integer
            )
                return null;
            var challenge = new ClientAttestationChallenge(
                body.Value<string>("challenge_id")!,
                body.Value<string>("nonce")!,
                body.Value<long>("expires_at_ms"),
                body.Value<long>("server_time_ms")
            );
            timeout.Token.ThrowIfCancellationRequested();
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            return await signer
                .TryCreateProofAsync(challenge, accountId, platform, version, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task CompleteAsync(string accountId, JObject proof, GhostSessionResult result)
    {
        if (signer is IAttestationRegistration registration)
        {
            try
            {
                await registration
                    .CompleteAsync(accountId, proof, result.Attested, result.ErrorCode)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Local registration is best effort. Preserve the session response.
            }
        }
    }
}
