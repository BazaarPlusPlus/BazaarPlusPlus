using Code = BazaarPlusPlus.Infrastructure.Integrity.EnvironmentIntegrityReasonCode;

namespace BazaarPlusPlus.Infrastructure.Integrity;

public enum EnvironmentIntegrityVerdict
{
    Clean,
    Dirty,
    UnverifiedBuild,
    DevBuild,
}

public enum EnvironmentIntegrityStage
{
    Startup,
    Action,
}

public enum EnvironmentIntegrityReasonCode
{
    ExtraLoaderPlugin,
    ExtraPluginFile,
    ForeignHarmonyOwner,
    ManifestMissing,
    ManifestInvalid,
    ManifestVersionMismatch,
    ManifestFileHashMismatch,
    ManifestSignatureInvalid,
    LaunchRecordUntrusted,
    DevBuildDetected,
    ProbeError,
}

public static class EnvironmentIntegrityWire
{
    public static string ToWireName(this EnvironmentIntegrityVerdict value) =>
        value switch
        {
            EnvironmentIntegrityVerdict.Clean => "clean",
            EnvironmentIntegrityVerdict.Dirty => "dirty",
            EnvironmentIntegrityVerdict.UnverifiedBuild => "unverified_build",
            EnvironmentIntegrityVerdict.DevBuild => "dev_build",
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };

    public static string ToWireName(this EnvironmentIntegrityStage value) =>
        value switch
        {
            EnvironmentIntegrityStage.Startup => "startup",
            EnvironmentIntegrityStage.Action => "action",
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };

    public static string ToWireName(this Code value) =>
        value switch
        {
            Code.ExtraLoaderPlugin => "extra_loader_plugin",
            Code.ExtraPluginFile => "extra_plugin_file",
            Code.ForeignHarmonyOwner => "foreign_harmony_owner",
            Code.ManifestMissing => "manifest_missing",
            Code.ManifestInvalid => "manifest_invalid",
            Code.ManifestVersionMismatch => "manifest_version_mismatch",
            Code.ManifestFileHashMismatch => "manifest_file_hash_mismatch",
            Code.ManifestSignatureInvalid => "manifest_signature_invalid",
            Code.LaunchRecordUntrusted => "launch_record_untrusted",
            Code.DevBuildDetected => "dev_build_detected",
            Code.ProbeError => "probe_error",
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };
}

public sealed record EnvironmentIntegrityFinding
{
    public Code Code { get; }
    public string? Detail { get; }

    public EnvironmentIntegrityFinding(Code code, string? detail = null)
    {
        Code = code;
        Detail = Token(detail);
    }

    internal static string? Token(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        var start = Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\')) + 1;
        var token = new string(
            value
                .Skip(start)
                .Where(c =>
                    c
                        is >= 'a'
                            and <= 'z'
                            or >= 'A'
                            and <= 'Z'
                            or >= '0'
                            and <= '9'
                            or '.'
                            or '-'
                            or '_'
                )
                .Take(64)
                .ToArray()
        );
        return token.Length == 0 ? null : token;
    }
}

public sealed record PayloadIntegrityCheckResult(
    IReadOnlyList<EnvironmentIntegrityFinding> Findings,
    bool HasMinisignVerification = false
);

public sealed record EnvironmentIntegrityProbeSnapshot(
    string Platform,
    EnvironmentIntegrityStage Stage,
    string RunningVersion,
    IReadOnlyCollection<string> AllowedLoaderPluginIds,
    IReadOnlyCollection<string> ObservedLoaderPluginIds,
    IReadOnlyCollection<string> AllowedPluginFilenames,
    IReadOnlyCollection<string> ObservedPluginFilenames,
    IReadOnlyCollection<string> AllowedHarmonyOwners,
    IReadOnlyCollection<string> ObservedHarmonyOwners,
    PayloadIntegrityCheckResult Payload,
    bool IsDevBuild,
    IReadOnlyCollection<string> ProbeErrorCodes
);

public sealed record EnvironmentIntegrityReport(
    EnvironmentIntegrityVerdict Verdict,
    EnvironmentIntegrityStage Stage,
    string Platform,
    IReadOnlyList<EnvironmentIntegrityFinding> Findings,
    long EvaluatedAtUnixMs,
    bool HasMinisignVerification
)
{
    public const int SchemaVersion = 1;

    public string ToCompactHeaderValue()
    {
        var header = $"v{SchemaVersion};{Verdict.ToWireName()}";
        var separator = ";";
        foreach (var code in Findings.Select(f => f.Code).Distinct())
        {
            var name = code.ToWireName();
            if (header.Length + 1 + name.Length > 128)
                break;
            header += separator + name;
            separator = ",";
        }
        return header;
    }

    public string ToLogSummary() =>
        $"{Stage.ToWireName()} {EnvironmentIntegrityFinding.Token(Platform)} {ToCompactHeaderValue()} minisign={HasMinisignVerification}";
}
