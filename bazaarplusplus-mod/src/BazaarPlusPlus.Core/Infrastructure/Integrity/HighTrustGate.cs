namespace BazaarPlusPlus.Infrastructure.Integrity;

public enum HighTrustGateMode
{
    Shadow,
    Enforce,
}

public sealed record HighTrustDecision(
    string Operation,
    HighTrustGateMode Mode,
    bool Allowed,
    bool WouldBlock,
    EnvironmentIntegrityReport Report
);

public sealed class HighTrustGate(HighTrustGateMode mode = HighTrustGateMode.Shadow)
{
    public HighTrustDecision Evaluate(string operation, EnvironmentIntegrityReport report)
    {
        var wouldBlock = report.Verdict != EnvironmentIntegrityVerdict.Clean;
        return new(
            operation,
            mode,
            mode == HighTrustGateMode.Shadow || !wouldBlock,
            wouldBlock,
            report
        );
    }
}
