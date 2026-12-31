using System.Security.Cryptography;
using System.Text;
using BazaarPlusPlus.Infrastructure.SelfUpdate;
using BazaarPlusPlus.ManagedPayload;
using Code = BazaarPlusPlus.Infrastructure.Integrity.EnvironmentIntegrityReasonCode;

namespace BazaarPlusPlus.Infrastructure.Integrity;

public sealed class ManagedPayloadIntegrityVerifier
{
    private readonly MinisignPublicKey _publicKey;

    public ManagedPayloadIntegrityVerifier()
        : this(ReleaseSigningKey.PublicKey) { }

    internal ManagedPayloadIntegrityVerifier(MinisignPublicKey publicKey) => _publicKey = publicKey;

    public PayloadIntegrityCheckResult Verify(string installRoot, string runningVersion) =>
        Verify(installRoot, runningVersion, SelfUpdateHost.Desktop);

#if NET
    public PayloadIntegrityCheckResult VerifyAndroid(
        string installRoot,
        string runningVersion,
        string launchRecordPath,
        int processId
    )
    {
        var result = Verify(installRoot, runningVersion, SelfUpdateHost.Android);
        var launch = LaunchRecordReading.Read(launchRecordPath, processId, runningVersion);
        return launch.Mode == LaunchRecordMode.Normal
            ? result
            : result with
            {
                Findings = result
                    .Findings.Append(new EnvironmentIntegrityFinding(Code.LaunchRecordUntrusted))
                    .ToArray(),
            };
    }
#endif

    private PayloadIntegrityCheckResult Verify(
        string installRoot,
        string runningVersion,
        SelfUpdateHost host
    )
    {
        var findings = new List<EnvironmentIntegrityFinding>();
        var signed = false;
        try
        {
            var path = SelfUpdatePaths.InstalledManifest(installRoot, host);
            if (!File.Exists(path))
                return new([new(Code.ManifestMissing)]);
            var bytes = File.ReadAllBytes(path);
            var manifest = ManagedPayloadManifest.Parse(bytes);
            var signature = path + ".minisig";
            if (File.Exists(signature))
            {
                signed = Minisign.Verify(_publicKey, bytes, File.ReadAllText(signature), out _);
                if (!signed)
                    findings.Add(new(Code.ManifestSignatureInvalid));
            }
            if (
                !ManagedPayloadVersion.TryParse(runningVersion, out var running)
                || running != Version.Parse(manifest.Version)
            )
                findings.Add(new(Code.ManifestVersionMismatch));

            using var sha = SHA256.Create();
            foreach (var file in manifest.Files)
            {
                try
                {
                    using var stream = File.OpenRead(Path.Combine(installRoot, file.Path));
                    var hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                    if (
                        stream.Length != file.Size
                        || !string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase)
                    )
                        findings.Add(new(Code.ManifestFileHashMismatch, file.Path));
                }
                catch (Exception ex)
                    when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    findings.Add(new(Code.ManifestFileHashMismatch, file.Path));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    findings.Add(new(Code.ProbeError, file.Path));
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
        {
            findings.Add(new(Code.ManifestInvalid));
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            findings.Add(new(Code.ProbeError));
        }
        return new(findings, signed);
    }
}
