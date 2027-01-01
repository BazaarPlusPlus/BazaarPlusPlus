#nullable enable
using System.Runtime.InteropServices;
using System.Text;
using BazaarPlusPlus.ModApi;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Android.Host;

internal sealed class OptionalAndroidAttestationSigner : IClientAttestationSigner
{
    private const int MaxBytes = 16384;
    private readonly Lazy<Sign?> _sign = new(Load);

    public bool IsAvailable => _sign.Value != null;

    public Task<JObject?> TryCreateProofAsync(
        ClientAttestationChallenge challenge,
        string accountId,
        string platform,
        string version,
        CancellationToken cancellationToken
    )
    {
        if (_sign.Value is not { } sign)
            return Task.FromResult<JObject?>(null);
        return Task.Run(
            () => CreateProof(sign, challenge, accountId, platform, version),
            cancellationToken
        );
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Sign(
        byte[] request,
        nuint length,
        [Out] byte[] output,
        nuint capacity,
        out nuint written
    );

    internal static JObject? CreateProof(
        Sign sign,
        ClientAttestationChallenge challenge,
        string accountId,
        string platform,
        string version
    )
    {
        var request = new JObject
        {
            ["challenge_id"] = challenge.ChallengeId,
            ["nonce"] = challenge.Nonce,
            ["account_id"] = accountId,
            ["platform"] = platform,
            ["version"] = version,
        };
        var bytes = Encoding.UTF8.GetBytes(request.ToString(Formatting.None));
        var output = new byte[1024];
        var status = sign(
            bytes,
            (nuint)bytes.Length,
            output,
            (nuint)output.Length,
            out var written
        );
        if (status == -2 && written > (nuint)output.Length && written <= MaxBytes)
        {
            output = new byte[(int)written];
            status = sign(bytes, (nuint)bytes.Length, output, written, out written);
        }
        if (status != 0 || written == 0 || written > (nuint)output.Length)
            return null;
        try
        {
            return JObject.Parse(new UTF8Encoding(false, true).GetString(output, 0, (int)written));
        }
        catch (JsonException)
        {
            return null;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static Sign? Load()
    {
        try
        {
            if (!NativeLibrary.TryLoad("libBppAttest.so", out var handle))
                return null;
            if (NativeLibrary.TryGetExport(handle, "bpp_attest_sign", out var address))
                return Marshal.GetDelegateForFunctionPointer<Sign>(address);
            NativeLibrary.Free(handle);
        }
        catch
        {
            return null;
        }
        return null;
    }
}
