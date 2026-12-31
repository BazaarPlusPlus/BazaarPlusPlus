#nullable enable
using System.Runtime.InteropServices;
using System.Text;
using BazaarPlusPlus.ModApi;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Host.Ios;

internal sealed class IosAttestationSigner : IClientAttestationSigner, IAttestationRegistration
{
    public bool IsAvailable => bpp_ios_attest_is_supported() == 1;

    public Task<JObject?> TryCreateProofAsync(
        ClientAttestationChallenge challenge,
        string accountId,
        string platform,
        string version,
        CancellationToken cancellationToken
    ) =>
        Task.Run(
            () =>
            {
                var id = Encoding.UTF8.GetBytes(challenge.ChallengeId);
                var nonce = Encoding.UTF8.GetBytes(challenge.Nonce);
                var account = Encoding.UTF8.GetBytes(accountId);
                var output = new byte[16384];
                var length = bpp_ios_attest_sign_challenge(
                    id,
                    id.Length,
                    nonce,
                    nonce.Length,
                    account,
                    account.Length,
                    output,
                    output.Length
                );
                cancellationToken.ThrowIfCancellationRequested();
                return length > 0 && length <= output.Length
                    ? JObject.Parse(Encoding.UTF8.GetString(output, 0, length))
                    : null;
            },
            cancellationToken
        );

    public Task CompleteAsync(string accountId, JObject proof, bool attested, string? errorCode) =>
        Task.Run(() =>
        {
            var account = Encoding.UTF8.GetBytes(accountId);
            if (errorCode == "attestation_invalid")
                bpp_ios_attest_reset_key(account, account.Length);
            else if (
                attested
                && (string?)proof["mode"] == "attest"
                && (string?)proof["key_id"] is string keyId
            )
            {
                var key = Encoding.UTF8.GetBytes(keyId);
                bpp_ios_attest_mark_attested(account, account.Length, key, key.Length);
            }
        });

    [DllImport("__Internal")]
    private static extern int bpp_ios_attest_is_supported();

    [DllImport("__Internal")]
    private static extern int bpp_ios_attest_sign_challenge(
        byte[] id,
        int idLength,
        byte[] nonce,
        int nonceLength,
        byte[] account,
        int accountLength,
        [Out] byte[] output,
        int capacity
    );

    [DllImport("__Internal")]
    private static extern void bpp_ios_attest_mark_attested(
        byte[] account,
        int length,
        byte[] key,
        int keyLength
    );

    [DllImport("__Internal")]
    private static extern void bpp_ios_attest_reset_key(byte[] account, int length);
}
