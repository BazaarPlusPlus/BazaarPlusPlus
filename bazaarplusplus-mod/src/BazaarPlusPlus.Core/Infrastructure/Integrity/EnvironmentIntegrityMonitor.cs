using BazaarPlusPlus.Infrastructure.Logging;

namespace BazaarPlusPlus.Infrastructure.Integrity;

public sealed record EnvironmentIntegrityProbe(
    string Platform,
    string Version,
    string[] AllowedPlugins,
    Func<IEnumerable<string>> Plugins,
    Func<IEnumerable<string>> UnexpectedFiles,
    string[] AllowedOwners,
    Func<IEnumerable<string>> Owners,
    Func<PayloadIntegrityCheckResult> VerifyPayload,
    Func<bool> IsDevBuild
);

public sealed class EnvironmentIntegrityMonitor
{
    private readonly EnvironmentIntegrityProbe _probe;
    private readonly HighTrustGate _gate = new(HighTrustGateMode.Shadow);
    private volatile EnvironmentIntegrityReport _latest;

    public EnvironmentIntegrityReport StartupReport { get; }
    public EnvironmentIntegrityReport LatestReport => _latest;

    public EnvironmentIntegrityMonitor(EnvironmentIntegrityProbe probe)
    {
        _probe = probe;
        StartupReport = _latest = EnvironmentIntegrityEvaluator.Evaluate(
            Capture(EnvironmentIntegrityStage.Startup),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        );
        var log = new BppLogEvent(
            BppLogFeatureScope.Plugin,
            "plugin.environment_integrity.startup"
        );
        BppLogField[] fields =
        [
            ("verdict", StartupReport.Verdict.ToWireName()),
            ("header", StartupReport.ToCompactHeaderValue()),
            ("minisign", StartupReport.HasMinisignVerification),
        ];
        if (StartupReport.Verdict == EnvironmentIntegrityVerdict.Dirty)
            BppLog.WarnEvent(log, fields);
        else
            BppLog.InfoEvent(log, fields);
    }

    public HighTrustDecision EvaluateAction(string operation)
    {
        var report = EnvironmentIntegrityEvaluator.MergeIncremental(
            LatestReport,
            Capture(EnvironmentIntegrityStage.Action),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        );
        _latest = report;
        return _gate.Evaluate(operation, report);
    }

    private EnvironmentIntegrityProbeSnapshot Capture(EnvironmentIntegrityStage stage)
    {
        var errors = new List<string>();
        T Read<T>(string code, Func<T> read, T fallback)
        {
            try
            {
                return read();
            }
            catch (Exception)
            {
                errors.Add(code);
                return fallback;
            }
        }

        var startup = stage == EnvironmentIntegrityStage.Startup;
        PayloadIntegrityCheckResult empty = new([]);
        return new(
            _probe.Platform,
            stage,
            _probe.Version,
            _probe.AllowedPlugins,
            Read("plugins", () => _probe.Plugins().ToArray(), []),
            [],
            Read("files", () => _probe.UnexpectedFiles().ToArray(), []),
            _probe.AllowedOwners,
            Read("harmony", () => _probe.Owners().ToArray(), []),
            startup ? Read("payload", _probe.VerifyPayload, empty) : empty,
            startup && Read("dev", _probe.IsDevBuild, false),
            errors
        );
    }
}
