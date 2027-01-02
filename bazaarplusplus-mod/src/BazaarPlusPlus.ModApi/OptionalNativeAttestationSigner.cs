#nullable enable
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.ModApi;

public sealed class OptionalNativeAttestationSigner : IClientAttestationSigner
{
    private const int MaxBytes = 16384;
    private readonly Lazy<Sign?> _sign;

    internal OptionalNativeAttestationSigner(Sign sign)
    {
        _sign = new Lazy<Sign?>(() => sign);
    }

    public OptionalNativeAttestationSigner(string? pluginDirectory = null)
    {
        _sign = new Lazy<Sign?>(() => Load(pluginDirectory));
    }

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

    private static JObject? CreateProof(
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

#if NET
    private static Sign? Load(string? directory)
    {
        try
        {
            const string library = "libBppAttest.so";
            var path = directory == null ? library : Path.Combine(directory, library);
            if (!NativeLibrary.TryLoad(path, out var handle))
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
#else
    private static Sign? Load(string? directory)
    {
        try
        {
            var windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            if (!windows && !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                return null;
            if (string.IsNullOrEmpty(directory) || !Path.IsPathFullyQualified(directory))
                return null;
            var path = Path.Combine(directory, windows ? "BppAttest.dll" : "libBppAttest.dylib");
            if (!File.Exists(path))
                return null;
            var handle = windows ? LoadLibraryW(path) : dlopen(path, 0x1 | 0x4);
            if (handle == IntPtr.Zero)
                return null;
            const string symbol = "bpp_attest_sign";
            var address = windows ? GetProcAddress(handle, symbol) : dlsym(handle, symbol);
            return address == IntPtr.Zero
                ? null
                : Marshal.GetDelegateForFunctionPointer<Sign>(address);
        }
        catch
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetProcAddress(IntPtr handle, string symbol);

    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern IntPtr dlopen(string path, int flags);

    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern IntPtr dlsym(IntPtr handle, string symbol);
#endif
}
