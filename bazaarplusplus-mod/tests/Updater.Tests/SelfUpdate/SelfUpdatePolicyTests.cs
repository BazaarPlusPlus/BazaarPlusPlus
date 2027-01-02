#nullable enable
using BazaarPlusPlus.Infrastructure.SelfUpdate;
using Xunit;

namespace SelfUpdate.Tests;

public sealed class SelfUpdatePolicyTests
{
    private static readonly string Digest = new('d', 64);

    private static ManagedPayloadRelease Release(
        string version = "3.3.0",
        int historyVersion = 1,
        string? digest = null
    ) =>
        new(
            version,
            new Uri($"https://cdn.example/{version}.zip"),
            10,
            new string('a', 64),
            "sig",
            historyVersion,
            digest ?? Digest
        );

    private static RunningManagedPayload Running(
        string version = "3.2.9.prod",
        int historyVersion = 1,
        string? digest = "d"
    ) => new(version, historyVersion, digest == "d" ? Digest : digest);

    [Theory]
    [InlineData("3.3.0.preview")]
    [InlineData("3.3.0")]
    [InlineData("3.3.0.prod")]
    [InlineData("3.3.0.t20260604.120000.dev")]
    [InlineData("4.0.0.preview")]
    [InlineData("not-a-version")]
    public void A_copy_at_or_past_the_release_or_unreadable_is_up_to_date(string current)
    {
        Assert.Equal(
            SelfUpdateDecision.UpToDate,
            SelfUpdatePolicy.Decide(Running(current), "3.3.0", Release(), staged: false)
        );
    }

    [Fact]
    public void An_unreadable_published_version_is_up_to_date()
    {
        Assert.Equal(
            SelfUpdateDecision.UpToDate,
            SelfUpdatePolicy.Decide(Running(), "not-a-version", Release(), staged: false)
        );
    }

    [Theory]
    [InlineData("3.2.9.prod")]
    [InlineData("3.2.9")]
    public void A_matching_release_is_staged_or_reported_staged(string current)
    {
        Assert.Equal(
            SelfUpdateDecision.Stage,
            SelfUpdatePolicy.Decide(Running(current), "3.3.0", Release(), staged: false)
        );
        Assert.Equal(
            SelfUpdateDecision.Staged,
            SelfUpdatePolicy.Decide(Running(current), "3.3.0", Release(), staged: true)
        );
    }

    [Fact]
    public void Android_can_migrate_history_but_still_requires_the_running_runtime_digest()
    {
        Assert.Equal(
            SelfUpdateDecision.Stage,
            SelfUpdatePolicy.Decide(
                Running(),
                "3.3.0",
                Release(historyVersion: 2),
                false,
                SelfUpdateHost.Android
            )
        );
        Assert.Equal(
            SelfUpdateDecision.ManualUpdate,
            SelfUpdatePolicy.Decide(
                Running(),
                "3.3.0",
                Release(historyVersion: 2, digest: new string('f', 64)),
                false,
                SelfUpdateHost.Android
            )
        );
    }

    [Fact]
    public void Anything_the_copy_cannot_take_by_itself_falls_back_to_a_manual_update()
    {
        Assert.Equal(
            SelfUpdateDecision.ManualUpdate,
            SelfUpdatePolicy.Decide(Running(), "3.3.0", null, staged: false)
        );
        // A history database schema change needs the installer, which must read the new schema.
        Assert.Equal(
            SelfUpdateDecision.ManualUpdate,
            SelfUpdatePolicy.Decide(Running(), "3.3.0", Release(historyVersion: 2), false)
        );
        Assert.Equal(
            SelfUpdateDecision.ManualUpdate,
            SelfUpdatePolicy.Decide(Running(), "3.3.0", Release(digest: new string('f', 64)), false)
        );
        // A development build has no installed manifest, so no digest of its own.
        Assert.Equal(
            SelfUpdateDecision.ManualUpdate,
            SelfUpdatePolicy.Decide(Running(digest: null), "3.3.0", Release(), false)
        );
        Assert.Equal(
            SelfUpdateDecision.ManualUpdate,
            SelfUpdatePolicy.Decide(Running(), "3.3.0", Release(version: "3.2.9"), false)
        );
    }

    [Fact]
    public void The_comparison_is_against_the_running_copy_not_the_previous_release()
    {
        var running = Running("3.1.0.prod", historyVersion: 1);
        Assert.Equal(
            SelfUpdateDecision.ManualUpdate,
            SelfUpdatePolicy.Decide(running, "3.3.0", Release(historyVersion: 2), false)
        );
        Assert.Equal(
            SelfUpdateDecision.Stage,
            SelfUpdatePolicy.Decide(running, "3.3.0", Release(historyVersion: 1), false)
        );
    }

    [Theory]
    [InlineData("6.9.0.prod", 1)]
    [InlineData("6.9.9.prod", 2)]
    public void A_6_9_x_client_encountering_a_7_0_0_release_with_changed_updater_digest_resolves_to_manual_update(
        string runningVersion,
        int runningHistorySchema
    )
    {
        var v6UpdaterDigest = new string('6', 64);
        var v7UpdaterDigest = new string('7', 64);
        var release700 = Release(version: "7.0.0", historyVersion: 1, digest: v7UpdaterDigest);

        Assert.Equal(
            SelfUpdateDecision.ManualUpdate,
            SelfUpdatePolicy.Decide(
                Running(runningVersion, runningHistorySchema, v6UpdaterDigest),
                "7.0.0",
                release700,
                staged: false,
                SelfUpdateHost.Desktop
            )
        );
        Assert.Equal(
            SelfUpdateDecision.ManualUpdate,
            SelfUpdatePolicy.Decide(
                Running(runningVersion, runningHistorySchema, v6UpdaterDigest),
                "7.0.0",
                release700,
                staged: false,
                SelfUpdateHost.Android
            )
        );

        var tempRoot = Directory.CreateTempSubdirectory("bpp-69x-to-700-").FullName;
        try
        {
            var installRoot = Path.Combine(tempRoot, "game");
            var manifestPath = SelfUpdatePaths.InstalledManifest(
                installRoot,
                SelfUpdateHost.Desktop
            );
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
            File.WriteAllText(
                manifestPath,
                "bpp-managed-payload-manifest 1\n"
                    + "version 6.9.9\n"
                    + "platform darwin-aarch64\n"
                    + $"history-database-user-version {runningHistorySchema}\n"
                    + $"non-managed-payload-digest {v6UpdaterDigest}\n"
                    + $"file {new string('a', 64)} 4 BepInEx/plugins/BazaarPlusPlus.dll\n"
            );

            var runningFromDisk = RunningManagedPayload.Read(
                manifestPath,
                runningVersion,
                runningHistorySchema
            );
            Assert.Equal(v6UpdaterDigest, runningFromDisk.NonManagedPayloadDigest);
            Assert.Equal(
                SelfUpdateDecision.ManualUpdate,
                SelfUpdatePolicy.Decide(
                    runningFromDisk,
                    "7.0.0",
                    release700,
                    staged: false,
                    SelfUpdateHost.Desktop
                )
            );
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
