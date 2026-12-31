using BazaarPlusPlus.Infrastructure.Integrity;
using Xunit;
using Code = BazaarPlusPlus.Infrastructure.Integrity.EnvironmentIntegrityReasonCode;
using Verdict = BazaarPlusPlus.Infrastructure.Integrity.EnvironmentIntegrityVerdict;

namespace Integrity.Tests;

public sealed class EnvironmentIntegrityTests
{
    private static readonly EnvironmentIntegrityProbeSnapshot Clean = new(
        "darwin-aarch64",
        EnvironmentIntegrityStage.Startup,
        "6.1.0",
        ["bpp.plugin", "loader"],
        ["bpp.plugin"],
        ["Main.dll"],
        ["Main.dll"],
        ["bpp.owner"],
        ["bpp.owner"],
        new([]),
        false,
        []
    );

    [Theory]
    [InlineData(Code.ManifestMissing, false, Verdict.UnverifiedBuild)]
    [InlineData(Code.ManifestVersionMismatch, false, Verdict.UnverifiedBuild)]
    [InlineData(Code.ProbeError, false, Verdict.UnverifiedBuild)]
    [InlineData(Code.ManifestMissing, true, Verdict.DevBuild)]
    [InlineData(Code.ManifestFileHashMismatch, true, Verdict.Dirty)]
    [InlineData(Code.ManifestInvalid, true, Verdict.Dirty)]
    [InlineData(Code.ManifestSignatureInvalid, true, Verdict.Dirty)]
    [InlineData(Code.LaunchRecordUntrusted, true, Verdict.Dirty)]
    public void Startup_precedence_survives_clean_rescan(Code code, bool dev, Verdict expected)
    {
        var startup = EnvironmentIntegrityEvaluator.Evaluate(
            Clean with
            {
                Payload = new([new(code)]),
                IsDevBuild = dev,
            },
            139
        );
        Assert.Equal(expected, startup.Verdict);
        Assert.Equal(dev, startup.Findings.Any(f => f.Code == Code.DevBuildDetected));
        var action = EnvironmentIntegrityEvaluator.MergeIncremental(startup, Clean, 501);
        Assert.Equal(expected, action.Verdict);
        Assert.Equal(startup.Findings, action.Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Either_loader_signal_alone_overrides_development(bool plugin)
    {
        var snapshot = Clean with
        {
            IsDevBuild = true,
            ObservedLoaderPluginIds = plugin ? ["other"] : [],
            ObservedPluginFilenames = plugin ? [] : ["other.dll"],
        };
        Assert.Equal(Verdict.Dirty, EnvironmentIntegrityEvaluator.Evaluate(snapshot, 456).Verdict);
    }

    [Fact]
    public void Rescan_detects_injection_and_retains_startup_signature()
    {
        var startup = EnvironmentIntegrityEvaluator.Evaluate(
            Clean with
            {
                Payload = new([], true),
            },
            213
        );
        Assert.Equal(Verdict.Clean, startup.Verdict);
        Assert.Equal("v1;clean", startup.ToCompactHeaderValue());
        Assert.Equal("startup", startup.Stage.ToWireName());
        var action = EnvironmentIntegrityEvaluator.MergeIncremental(
            startup,
            Clean with
            {
                ObservedHarmonyOwners = ["bpp.owner", "hook"],
            },
            478
        );
        Assert.Equal("action", action.Stage.ToWireName());
        Assert.Equal(478, action.EvaluatedAtUnixMs);
        Assert.True(action.HasMinisignVerification);
        Assert.Equal(Verdict.Dirty, action.Verdict);
        Assert.Equal(
            new EnvironmentIntegrityFinding(Code.ForeignHarmonyOwner, "hook"),
            Assert.Single(action.Findings)
        );
    }

    [Fact]
    public void Foreign_inventory_beats_dev_and_is_sorted_after_sanitizing()
    {
        var snapshot = Clean with
        {
            ObservedLoaderPluginIds = ["z", "bpp.plugin", "a", "z"],
            ObservedPluginFilenames = [@"C:\Users\alice\Ext.dll", "/home/bob/Ext.dll", "Main.dll"],
            ObservedHarmonyOwners = ["bad.3\r\n,;:|\u200B\t_x-2 "],
            IsDevBuild = true,
        };
        var report = EnvironmentIntegrityEvaluator.Evaluate(snapshot, 128);
        Assert.Equal(Verdict.Dirty, report.Verdict);
        Assert.Equal(
            new EnvironmentIntegrityFinding[]
            {
                new(Code.ExtraLoaderPlugin, "a"),
                new(Code.ExtraLoaderPlugin, "z"),
                new(Code.ExtraPluginFile, "Ext.dll"),
                new(Code.ForeignHarmonyOwner, "bad.3_x-2"),
                new(Code.DevBuildDetected),
            },
            report.Findings
        );
        Assert.Equal(
            "v1;dirty;extra_loader_plugin,extra_plugin_file,foreign_harmony_owner,dev_build_detected",
            report.ToCompactHeaderValue()
        );
        Assert.DoesNotContain("alice", report.ToLogSummary());
        Assert.Equal(
            new string('x', 64),
            new EnvironmentIntegrityFinding(Code.ExtraPluginFile, new string('x', 73)).Detail
        );
        Assert.Null(new EnvironmentIntegrityFinding(Code.ProbeError, "/home/alice/").Detail);
    }

    [Fact]
    public void Probe_failures_are_unverified_and_capped_in_ordinal_order()
    {
        var errors = Enumerable.Range(1, 25).Select(i => $"err{i:D2}").ToArray();
        var report = EnvironmentIntegrityEvaluator.Evaluate(
            Clean with
            {
                ProbeErrorCodes = errors.Reverse().ToArray(),
            },
            47
        );
        Assert.Equal(Verdict.UnverifiedBuild, report.Verdict);
        Assert.Equal("v1;unverified_build;probe_error", report.ToCompactHeaderValue());
        Assert.Equal(errors.Take(16), report.Findings.Select(f => f.Detail));
    }

    [Fact]
    public void Header_stops_at_whole_codes_and_never_contains_details()
    {
        var report = EnvironmentIntegrityEvaluator.Evaluate(
            Clean with
            {
                Payload = new(
                    Enum.GetValues<Code>()
                        .Select(c => new EnvironmentIntegrityFinding(c, "private"))
                        .ToArray()
                ),
            },
            798
        );
        var header = report.ToCompactHeaderValue();
        Assert.InRange(header.Length, 1, 128);
        Assert.All(header, c => Assert.InRange(c, '!', '~'));
        Assert.Equal(
            "v1;dirty;extra_loader_plugin,extra_plugin_file,foreign_harmony_owner,manifest_missing,manifest_invalid,manifest_version_mismatch",
            header
        );
    }

    [Theory]
    [InlineData(Verdict.Clean, false)]
    [InlineData(Verdict.Dirty, true)]
    [InlineData(Verdict.UnverifiedBuild, true)]
    [InlineData(Verdict.DevBuild, true)]
    public void Shadow_predicts_enforcement(Verdict verdict, bool block)
    {
        var report = EnvironmentIntegrityEvaluator.Evaluate(Clean, 102) with { Verdict = verdict };
        Assert.Equal(
            new HighTrustDecision("seal", HighTrustGateMode.Shadow, true, block, report),
            new HighTrustGate().Evaluate("seal", report)
        );
        Assert.Equal(
            new HighTrustDecision("seal", HighTrustGateMode.Enforce, !block, block, report),
            new HighTrustGate(HighTrustGateMode.Enforce).Evaluate("seal", report)
        );
    }
}
