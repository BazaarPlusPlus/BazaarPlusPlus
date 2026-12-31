using Code = BazaarPlusPlus.Infrastructure.Integrity.EnvironmentIntegrityReasonCode;
using Verdict = BazaarPlusPlus.Infrastructure.Integrity.EnvironmentIntegrityVerdict;

namespace BazaarPlusPlus.Infrastructure.Integrity;

public static class EnvironmentIntegrityEvaluator
{
    public const int MaxFindings = 16;

    public static EnvironmentIntegrityReport Evaluate(
        EnvironmentIntegrityProbeSnapshot snapshot,
        long evaluatedAtUnixMs
    ) => Evaluate(snapshot, evaluatedAtUnixMs, null);

    public static EnvironmentIntegrityReport MergeIncremental(
        EnvironmentIntegrityReport startupReport,
        EnvironmentIntegrityProbeSnapshot actionSnapshot,
        long evaluatedAtUnixMs
    ) =>
        Evaluate(
            actionSnapshot with
            {
                Stage = EnvironmentIntegrityStage.Action,
                Platform = startupReport.Platform,
            },
            evaluatedAtUnixMs,
            startupReport
        );

    private static EnvironmentIntegrityReport Evaluate(
        EnvironmentIntegrityProbeSnapshot snapshot,
        long evaluatedAtUnixMs,
        EnvironmentIntegrityReport? startup
    )
    {
        var findings = new HashSet<EnvironmentIntegrityFinding>(
            startup?.Findings ?? snapshot.Payload.Findings
        );
        void Check(IEnumerable<string> observed, IEnumerable<string> allowed, Code code)
        {
            foreach (var token in observed.Except(allowed, StringComparer.Ordinal))
                findings.Add(new(code, token));
        }
        Check(
            snapshot.ObservedLoaderPluginIds,
            snapshot.AllowedLoaderPluginIds,
            Code.ExtraLoaderPlugin
        );
        Check(
            snapshot.ObservedPluginFilenames,
            snapshot.AllowedPluginFilenames,
            Code.ExtraPluginFile
        );
        Check(
            snapshot.ObservedHarmonyOwners,
            snapshot.AllowedHarmonyOwners,
            Code.ForeignHarmonyOwner
        );
        foreach (var error in snapshot.ProbeErrorCodes)
            findings.Add(new(Code.ProbeError, error));
        if (snapshot.IsDevBuild)
            findings.Add(new(Code.DevBuildDetected));

        // Decide before truncating. The startup verdict also survives a truncated evidence list.
        return new(
            Decide(findings, startup?.Verdict),
            snapshot.Stage,
            EnvironmentIntegrityFinding.Token(snapshot.Platform) ?? "unknown",
            findings
                .OrderBy(f => f.Code)
                .ThenBy(f => f.Detail, StringComparer.Ordinal)
                .Take(MaxFindings)
                .ToArray(),
            evaluatedAtUnixMs,
            startup?.HasMinisignVerification ?? snapshot.Payload.HasMinisignVerification
        );
    }

    private static Verdict Decide(HashSet<EnvironmentIntegrityFinding> findings, Verdict? startup)
    {
        if (
            startup == Verdict.Dirty
            || findings.Any(f =>
                f.Code
                    is Code.ExtraLoaderPlugin
                        or Code.ExtraPluginFile
                        or Code.ForeignHarmonyOwner
                        or Code.ManifestFileHashMismatch
                        or Code.ManifestSignatureInvalid
                        or Code.ManifestInvalid
                        or Code.LaunchRecordUntrusted
            )
        )
            return Verdict.Dirty;
        if (startup == Verdict.DevBuild || findings.Any(f => f.Code == Code.DevBuildDetected))
            return Verdict.DevBuild;
        return startup == Verdict.UnverifiedBuild || findings.Count > 0
            ? Verdict.UnverifiedBuild
            : Verdict.Clean;
    }
}
