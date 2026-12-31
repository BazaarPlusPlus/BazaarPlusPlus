using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.ModApi;

public sealed record ClientAttestationChallenge(
    string ChallengeId,
    string Nonce,
    long ExpiresAtMs,
    long ServerTimeMs
);

public interface IClientAttestationSigner
{
    bool IsAvailable { get; }
    Task<JObject?> TryCreateProofAsync(
        ClientAttestationChallenge challenge,
        string accountId,
        string platform,
        string version,
        CancellationToken cancellationToken
    );
}

public interface IAttestationRegistration
{
    Task CompleteAsync(string accountId, JObject proof, bool attested, string? errorCode);
}
