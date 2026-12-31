using BazaarPlusPlus.Infrastructure.Integrity;
using Xunit;
using Code = BazaarPlusPlus.Infrastructure.Integrity.EnvironmentIntegrityReasonCode;
using Verdict = BazaarPlusPlus.Infrastructure.Integrity.EnvironmentIntegrityVerdict;

namespace Integrity.Tests;

public sealed class EnvironmentIntegrityMonitorTests
{
    private static EnvironmentIntegrityProbe Clean =>
        new(
            "desktop",
            "6.1.0",
            ["own"],
            () => ["own"],
            () => [],
            ["id"],
            () => ["id"],
            () => new([], true),
            () => false
        );

    [Fact]
    public async Task Action_publishes_hot_injection_to_background_readers_without_rehashing()
    {
        var hashes = 0;
        var owners = new List<string> { "id" };
        var monitor = new EnvironmentIntegrityMonitor(
            Clean with
            {
                Owners = () => owners,
                VerifyPayload = () =>
                {
                    hashes++;
                    return new([], true);
                },
            }
        );
        Assert.Same(monitor.StartupReport, monitor.LatestReport);
        Assert.Equal(Verdict.Clean, monitor.StartupReport.Verdict);
        owners.Add("foreign");
        var decision = monitor.EvaluateAction("seal");
        Assert.True(decision.Allowed);
        Assert.True(decision.WouldBlock);
        Assert.Equal(HighTrustGateMode.Shadow, decision.Mode);
        Assert.Equal("seal", decision.Operation);
        Assert.Equal(Verdict.Dirty, decision.Report.Verdict);
        Assert.Equal(EnvironmentIntegrityStage.Action, decision.Report.Stage);
        Assert.True(decision.Report.HasMinisignVerification);
        Assert.Equal(
            new EnvironmentIntegrityFinding(Code.ForeignHarmonyOwner, "foreign"),
            Assert.Single(decision.Report.Findings)
        );
        Assert.Same(decision.Report, await Task.Run(() => monitor.LatestReport));
        Assert.Equal(Verdict.Clean, monitor.StartupReport.Verdict);
        owners.Remove("foreign");
        Assert.True(monitor.EvaluateAction("retry").WouldBlock);
        Assert.Equal(1, hashes);
    }

    [Fact]
    public void Startup_errors_survive_refresh_and_do_not_hide_new_loader_evidence()
    {
        var injected = false;
        var monitor = new EnvironmentIntegrityMonitor(
            Clean with
            {
                VerifyPayload = () => throw new IOException("/Users/private"),
                Plugins = () => injected ? ["extra"] : [],
                UnexpectedFiles = () => injected ? ["extra.dll"] : [],
                Owners = () => injected ? throw new InvalidOperationException() : [],
            }
        );
        Assert.Equal(Verdict.UnverifiedBuild, monitor.StartupReport.Verdict);
        Assert.Equal(
            new EnvironmentIntegrityFinding(Code.ProbeError, "payload"),
            Assert.Single(monitor.StartupReport.Findings)
        );
        injected = true;
        var action = monitor.EvaluateAction("upload");
        Assert.True(action.Allowed);
        Assert.Equal(Verdict.Dirty, action.Report.Verdict);
        Assert.Equal(
            new EnvironmentIntegrityFinding[]
            {
                new(Code.ExtraLoaderPlugin, "extra"),
                new(Code.ExtraPluginFile, "extra.dll"),
                new(Code.ProbeError, "harmony"),
                new(Code.ProbeError, "payload"),
            },
            action.Report.Findings
        );
    }
}
