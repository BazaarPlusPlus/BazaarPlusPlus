#nullable enable
using System.Security.Cryptography;
using System.Text;
using BazaarPlusPlus.Infrastructure.Integrity;
using BazaarPlusPlus.ManagedPayload;
using BazaarPlusPlus.TestSupport;
using BazaarPlusPlus.Updater;
using Xunit;

namespace Updater.Tests;

public sealed class SwapTests : IDisposable
{
    private const string Platform = "darwin-aarch64";
    private const string Plugins = "BepInEx/plugins/";
    private static readonly string Digest = new('d', 64);

    private readonly string _root = Directory.CreateTempSubdirectory("bpp-updater-").FullName;
    private string _stageDigest = Digest;
    private int _stageHistoryVersion = 1;
    private readonly List<string> _log = new();

    private string InstallRoot => Path.Combine(_root, "game");
    private string Updates =>
        Path.Combine(InstallRoot, UpdaterRun.DataRootDirectoryName, "Updates");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Tempo_history_survives_replacing_the_windows_build()
    {
        var build = Path.Combine(InstallRoot, "buildx64");
        var old = Path.Combine(build, UpdaterRun.DataRootDirectoryName);
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "history"), "existing");

        Assert.Equal(
            old,
            DesktopDataRoot.Resolve(
                build,
                UpdaterRun.DataRootDirectoryName,
                UpdaterRun.MacPlatformKey
            )
        );
        var stable = DesktopDataRoot.Resolve(
            build,
            UpdaterRun.DataRootDirectoryName,
            UpdaterRun.WindowsPlatformKey
        );
        Directory.Delete(build, recursive: true);
        Directory.CreateDirectory(build);
        Assert.Equal(
            stable,
            DesktopDataRoot.Resolve(
                build,
                UpdaterRun.DataRootDirectoryName,
                UpdaterRun.WindowsPlatformKey
            )
        );
        Assert.Equal("existing", TestInputs.Scratch(Path.Combine(stable, "history")));
    }

    [Fact]
    public void Mac_Tempo_moves_history_out_of_the_game_build_and_leaves_Steam_local()
    {
        var build = Path.Combine(InstallRoot, "buildarm64");
        var bundle = Path.Combine(build, "TheBazaar_ARM64.app");
        Directory.CreateDirectory(bundle);
        var old = Path.Combine(build, UpdaterRun.DataRootDirectoryName);
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "history"), "existing");
        var stable = DesktopDataRoot.Resolve(
            build,
            UpdaterRun.DataRootDirectoryName,
            UpdaterRun.MacPlatformKey
        );
        Assert.Equal(Path.Combine(InstallRoot, UpdaterRun.DataRootDirectoryName), stable);
        Directory.Delete(build, recursive: true);
        Directory.CreateDirectory(bundle);
        Assert.Equal("existing", TestInputs.Scratch(Path.Combine(stable, "history")));
        var steam = Path.Combine(_root, "steamapps", "common", "The Bazaar");
        Assert.Equal(
            Path.Combine(steam, UpdaterRun.DataRootDirectoryName),
            DesktopDataRoot.Resolve(
                steam,
                UpdaterRun.DataRootDirectoryName,
                UpdaterRun.MacPlatformKey
            )
        );
    }

    [Fact]
    public void A_file_at_the_Tempo_destination_preserves_the_existing_history()
    {
        var build = Path.Combine(InstallRoot, "buildx64");
        var old = Path.Combine(build, UpdaterRun.DataRootDirectoryName);
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "history"), "old");
        File.WriteAllText(Path.Combine(InstallRoot, UpdaterRun.DataRootDirectoryName), "occupied");
        Assert.Equal(
            old,
            DesktopDataRoot.Resolve(
                build,
                UpdaterRun.DataRootDirectoryName,
                UpdaterRun.WindowsPlatformKey
            )
        );
        Assert.Equal("old", TestInputs.Scratch(Path.Combine(old, "history")));
    }

    [Theory]
    [InlineData(Platform, Plugins)]
    [InlineData(UpdaterRun.AndroidPlatformKey, "MelonLoader/Mods/")]
    public void Installs_and_replaces_the_signed_manifest(string platform, string directory)
    {
        var android = platform == UpdaterRun.AndroidPlatformKey;
        var manifest = InstallPath(directory + "BazaarPlusPlus.managed-manifest.txt");
        var verifier = new ManagedPayloadIntegrityVerifier(TestSigner.Default.MinisignKey);
        var launch = Path.Combine(_root, "launch.json");
        File.WriteAllText(launch, LaunchRecordTests.Golden());

        foreach (var version in new[] { "6.0.9", "6.1.0" })
        {
            var stage = Stage(version, TestSigner.Default, platform, directory, ("A.dll", version));
            var bytes = TestInputs.ScratchBytes(Path.Combine(stage, "manifest.txt"));
            var signature = TestInputs.ScratchBytes(Path.Combine(stage, "manifest.txt.minisig"));

            Assert.Equal(SwapOutcome.Applied, Run(platform: platform));
            Assert.Equal(bytes, TestInputs.ScratchBytes(manifest));
            Assert.Equal(signature, TestInputs.ScratchBytes(manifest + ".minisig"));
        }

        var result = android
            ? verifier.VerifyAndroid(InstallRoot, "6.1.0", launch, 12345)
            : verifier.Verify(InstallRoot, "6.1.0");
        Assert.True(result.HasMinisignVerification);
        Assert.Empty(result.Findings);
    }

    [Theory]
    [InlineData(Platform, Plugins, false)]
    [InlineData(Platform, Plugins, true)]
    [InlineData(UpdaterRun.AndroidPlatformKey, "MelonLoader/Mods/", false)]
    [InlineData(UpdaterRun.AndroidPlatformKey, "MelonLoader/Mods/", true)]
    public void Manifest_copy_failure_rolls_back_the_signature(
        string platform,
        string directory,
        bool upgrade
    )
    {
        var manifest = directory + "BazaarPlusPlus.managed-manifest.txt";
        var signature = manifest + ".minisig";
        if (upgrade)
        {
            WriteInstall(directory + "BazaarPlusPlus.version", "6.0.0");
            WriteInstall(signature, "previous signature");
        }
        // Block the manifest copy after the signature has been placed.
        Directory.CreateDirectory(InstallPath(manifest));
        Stage("6.0.1", TestSigner.Default, platform, directory, ("A.dll", "new"));

        Assert.Equal(SwapOutcome.RolledBack, Run(platform: platform));
        if (upgrade)
            Assert.Equal("previous signature", ReadInstall(signature));
        else
            Assert.False(File.Exists(InstallPath(signature)));
    }

    [Fact]
    public void Swaps_in_a_newer_payload_and_removes_only_managed_residue()
    {
        Install("6.0.0", ("A.dll", "a-old"), ("B.dll", "b-old"));
        WriteInstall(Plugins + "ThirdParty.dll", "theirs");
        Stage("6.0.1", ("A.dll", "a-new"), ("C.dll", "c-new"));

        Assert.Equal(SwapOutcome.Applied, Run());

        Assert.Equal("a-new", ReadInstall(Plugins + "A.dll"));
        Assert.Equal("c-new", ReadInstall(Plugins + "C.dll"));
        Assert.False(File.Exists(InstallPath(Plugins + "B.dll")));
        Assert.Equal("theirs", ReadInstall(Plugins + "ThirdParty.dll"));
        Assert.Equal(
            ManifestText("6.0.1", Platform, ("A.dll", "a-new"), ("C.dll", "c-new")),
            ReadInstall(ManagedPayloadHost.BepInEx.InstalledManifestPath)
        );
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
        Assert.Contains(
            _log,
            line =>
                line.Contains(
                    "event=updater.swap.applied from=6.0.0 to=6.0.1 files=2 removed=1",
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public void Swaps_over_a_development_install_by_its_version_file()
    {
        WriteInstall(Plugins + "BazaarPlusPlus.version", "6.0.0.t20261022.120000.dev\n");
        WriteInstall(Plugins + "A.dll", "a-dev");
        Stage("6.0.1", ("A.dll", "a-new"));

        Assert.Equal(SwapOutcome.Applied, Run());

        Assert.Equal("a-new", ReadInstall(Plugins + "A.dll"));
    }

    [Fact]
    public void Deletes_a_staged_payload_that_is_not_newer()
    {
        Install("6.0.1", ("A.dll", "a-installed"));
        Stage("6.0.1", ("A.dll", "a-same"));
        Stage("6.0.0", ("A.dll", "a-older"));

        Assert.Equal(SwapOutcome.NothingStaged, Run());

        Assert.Equal("a-installed", ReadInstall(Plugins + "A.dll"));
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
    }

    [Fact]
    public void Applies_the_newest_staged_payload_and_drops_the_older_ones()
    {
        Install("6.0.0", ("A.dll", "a-old"));
        Stage("6.0.1", ("A.dll", "a-601"));
        Stage("6.0.2", ("A.dll", "a-602"));

        Assert.Equal(SwapOutcome.Applied, Run());

        Assert.Equal("a-602", ReadInstall(Plugins + "A.dll"));
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
    }

    [Fact]
    public void Rejects_a_payload_signed_by_another_key()
    {
        Install("6.0.0", ("A.dll", "a-old"));
        Stage("6.0.1", new TestSigner(new byte[32], TestSigner.Default.KeyId), ("A.dll", "a-new"));

        Assert.Equal(SwapOutcome.Rejected, Run());

        Assert.Equal("a-old", ReadInstall(Plugins + "A.dll"));
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
        Assert.Contains(
            _log,
            line => line.Contains("reason_code=signature_invalid", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Rejects_a_file_changed_after_signing()
    {
        Install("6.0.0", ("A.dll", "a-old"));
        var staged = Stage("6.0.1", ("A.dll", "a-new"));
        File.WriteAllText(StagedManagedPayload.StagedFilePath(staged, Plugins + "A.dll"), "a-bad");

        Assert.Equal(SwapOutcome.Rejected, Run());

        Assert.Equal("a-old", ReadInstall(Plugins + "A.dll"));
        Assert.Contains(
            _log,
            line => line.Contains("reason_code=file_hash_mismatch", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Rejects_a_payload_for_another_platform_or_outside_the_plugins_directory()
    {
        Install("6.0.0", ("A.dll", "a-old"));
        Stage("6.0.1", TestSigner.Default, "windows-x86_64", Plugins, ("A.dll", "a-new"));

        Assert.Equal(SwapOutcome.Rejected, Run());
        Assert.True(
            _log.Any(line =>
                line.Contains("reason_code=platform_mismatch", StringComparison.Ordinal)
            ),
            string.Join("\n", _log)
        );

        Stage("6.0.2", TestSigner.Default, Platform, "BepInEx/patchers/", ("Evil.dll", "x"));
        Assert.Equal(SwapOutcome.Rejected, Run());
        Assert.Contains(
            _log,
            line =>
                line.Contains("reason_code=path_outside_managed_payload", StringComparison.Ordinal)
        );
        Assert.False(File.Exists(InstallPath("BepInEx/patchers/Evil.dll")));
        Assert.Equal("a-old", ReadInstall(Plugins + "A.dll"));
    }

    [Fact]
    public void Rejects_a_payload_whose_non_managed_files_differ_from_the_install()
    {
        Install("6.0.0", ("A.dll", "a-old"));
        _stageDigest = new string('f', 64);
        Stage("6.0.1", ("A.dll", "a-new"));

        Assert.Equal(SwapOutcome.Rejected, Run());

        Assert.Equal("a-old", ReadInstall(Plugins + "A.dll"));
        Assert.Contains(
            _log,
            line =>
                line.Contains("reason_code=non_managed_payload_mismatch", StringComparison.Ordinal)
        );
    }

    // Inside the Android App the installed Mods record the runtime of the App that staged them;
    // the one running is the Launch Record's (root ADR 0012).
    [Fact]
    public void A_launch_record_runtime_replaces_the_installed_digest()
    {
        Install("6.0.0", ("A.dll", "a-old"));
        var runtime = new string('f', 64);
        _stageDigest = runtime;
        Stage("6.0.1", ("A.dll", "a-new"));

        Assert.Equal(SwapOutcome.Applied, Run(runtime));

        Assert.Equal("a-new", ReadInstall(Plugins + "A.dll"));
    }

    [Fact]
    public void A_payload_for_another_runtime_than_the_launch_record_s_is_rejected()
    {
        Install("6.0.0", ("A.dll", "a-old"));
        Stage("6.0.1", ("A.dll", "a-new"));

        Assert.Equal(SwapOutcome.Rejected, Run(new string('e', 64)));

        Assert.Equal("a-old", ReadInstall(Plugins + "A.dll"));
        Assert.Contains(
            _log,
            line =>
                line.Contains("reason_code=non_managed_payload_mismatch", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void A_fresh_install_in_the_android_app_still_checks_the_runtime()
    {
        WriteInstall(Plugins + "BazaarPlusPlus.version", "6.0.0\n");
        Stage("6.0.1", ("A.dll", "a-new"));

        Assert.Equal(SwapOutcome.Rejected, Run(new string('e', 64)));
    }

    [Fact]
    public void A_launch_record_runtime_keeps_the_history_and_version_checks_on_the_install()
    {
        Install("6.0.0", ("A.dll", "a-old"));
        _stageHistoryVersion = 2;
        Stage("6.0.1", ("A.dll", "a-new"));

        Assert.Equal(SwapOutcome.Rejected, Run(Digest));
        Assert.Contains(
            _log,
            line => line.Contains("reason_code=history_database_mismatch", StringComparison.Ordinal)
        );

        _stageHistoryVersion = 1;
        Stage("6.0.0", ("A.dll", "a-same"));
        Assert.Equal(SwapOutcome.NothingStaged, Run(Digest));
        Assert.Equal("a-old", ReadInstall(Plugins + "A.dll"));
    }

    [Fact]
    public void Rejects_any_payload_over_an_installed_manifest_that_does_not_parse()
    {
        WriteInstall(ManagedPayloadHost.BepInEx.InstalledManifestPath, "not a manifest\n");
        WriteInstall(Plugins + "BazaarPlusPlus.version", "6.0.0\n");
        WriteInstall(Plugins + "A.dll", "a-old");
        Stage("6.0.1", ("A.dll", "a-new"));

        Assert.Equal(SwapOutcome.Rejected, Run());

        Assert.Equal("a-old", ReadInstall(Plugins + "A.dll"));
        Assert.Contains(
            _log,
            line =>
                line.Contains("reason_code=installed_manifest_invalid", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void A_failed_step_rolls_every_file_back()
    {
        Install("6.0.0", ("A.dll", "a-old"), ("B.dll", "b-old"));
        Stage("6.0.1", ("A.dll", "a-new"), ("C.dll", "c-new"));
        // Block C.dll with a directory to force failure after A.dll and the residue B.dll have moved.
        Directory.CreateDirectory(InstallPath(Plugins + "C.dll"));

        Assert.Equal(SwapOutcome.RolledBack, Run());

        Assert.Equal("a-old", ReadInstall(Plugins + "A.dll"));
        Assert.Equal("b-old", ReadInstall(Plugins + "B.dll"));
        Assert.Equal(
            ManifestText("6.0.0", Platform, ("A.dll", "a-old"), ("B.dll", "b-old")),
            ReadInstall(ManagedPayloadHost.BepInEx.InstalledManifestPath)
        );
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_interrupted_swap_is_rolled_back_on_the_next_start(bool hadSignature)
    {
        Install("6.0.0", ("A.dll", "a-old"));
        var swap = Path.Combine(Updates, ".swap");
        Directory.CreateDirectory(Path.Combine(swap, "backup", "BepInEx", "plugins"));
        File.Move(
            InstallPath(Plugins + "A.dll"),
            Path.Combine(swap, "backup", "BepInEx", "plugins", "A.dll")
        );
        WriteInstall(Plugins + "A.dll", "a-half");
        const string signature = Plugins + "BazaarPlusPlus.managed-manifest.txt.minisig";
        if (hadSignature)
            File.WriteAllText(Path.Combine(swap, "backup", signature), "previous signature");
        WriteInstall(signature, "partial signature");
        File.WriteAllText(
            Path.Combine(swap, "journal.txt"),
            $"swap 6.0.1\naside {Plugins}A.dll\nplaced {Plugins}A.dll\n"
                + (hadSignature ? $"aside {signature}\n" : "")
                + $"placed {signature}\n"
        );

        Assert.Equal(SwapOutcome.NothingStaged, Run());

        Assert.Equal("a-old", ReadInstall(Plugins + "A.dll"));
        if (hadSignature)
            Assert.Equal("previous signature", ReadInstall(signature));
        else
            Assert.False(File.Exists(InstallPath(signature)));
        Assert.False(Directory.Exists(swap));
        Assert.Contains(
            _log,
            line =>
                line.Contains(
                    "event=updater.swap.recovered version=6.0.1",
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public void A_committed_swap_is_only_cleaned_up_on_the_next_start()
    {
        Install("6.0.1", ("A.dll", "a-new"));
        var swap = Path.Combine(Updates, ".swap");
        Directory.CreateDirectory(Path.Combine(swap, "backup", "BepInEx", "plugins"));
        File.WriteAllText(Path.Combine(swap, "backup", "BepInEx", "plugins", "A.dll"), "a-old");
        File.WriteAllText(
            Path.Combine(swap, "journal.txt"),
            $"swap 6.0.1\naside {Plugins}A.dll\nplaced {Plugins}A.dll\ncommit 6.0.1\n"
        );

        Run();

        Assert.Equal("a-new", ReadInstall(Plugins + "A.dll"));
        Assert.False(Directory.Exists(swap));
    }

    [Theory]
    [InlineData("6.9.0", true, true, nameof(SwapOutcome.Applied), null)]
    [InlineData("6.9.0", false, true, nameof(SwapOutcome.Rejected), "non_managed_payload_mismatch")]
    [InlineData("6.9.0", true, false, nameof(SwapOutcome.Rejected), "installed_manifest_invalid")]
    [InlineData("6.6.7", true, true, nameof(SwapOutcome.NothingStaged), null)]
    [InlineData("6.6.6", true, true, nameof(SwapOutcome.NothingStaged), null)]
    public void Android_allows_a_history_upgrade_but_keeps_runtime_manifest_and_version_checks(
        string version,
        bool matchingRuntime,
        bool validInstall,
        string expected,
        string? reason
    )
    {
        const string platform = UpdaterRun.AndroidPlatformKey;
        const string mods = "MelonLoader/Mods/";
        var host = ManagedPayloadHost.MelonLoader;
        WriteInstall(mods + "A.dll", "old");
        WriteInstall(
            host.InstalledManifestPath,
            validInstall ? ManifestText("6.6.7", platform, mods, [("A.dll", "old")]) : "invalid"
        );
        _stageHistoryVersion = 2;
        Stage(version, TestSigner.Default, platform, mods, ("A.dll", "new"));

        var outcome = new ManagedPayloadSwap(
            InstallRoot,
            Path.Combine(InstallRoot, UpdaterRun.DataRootDirectoryName),
            host,
            platform,
            TestSigner.Default.MinisignKey,
            new UpdaterLog(_log.Add, _log.Add, _log.Add),
            matchingRuntime ? Digest : new string('e', 64)
        ).Run();

        Assert.Equal(expected, outcome.ToString());
        Assert.Equal(outcome == SwapOutcome.Applied ? "new" : "old", ReadInstall(mods + "A.dll"));
        if (reason != null)
            Assert.Contains(
                _log,
                line => line.Contains("reason_code=" + reason, StringComparison.Ordinal)
            );
    }

    private SwapOutcome Run(string? runtimeDigest = null, string platform = Platform) =>
        new ManagedPayloadSwap(
            InstallRoot,
            Path.Combine(InstallRoot, UpdaterRun.DataRootDirectoryName),
            platform == UpdaterRun.AndroidPlatformKey
                ? ManagedPayloadHost.MelonLoader
                : ManagedPayloadHost.BepInEx,
            platform,
            TestSigner.Default.MinisignKey,
            new UpdaterLog(_log.Add, _log.Add, _log.Add),
            runtimeDigest
        ).Run();

    private void Install(string version, params (string Name, string Content)[] files)
    {
        foreach (var (name, content) in files)
            WriteInstall(Plugins + name, content);
        WriteInstall(
            ManagedPayloadHost.BepInEx.InstalledManifestPath,
            ManifestText(version, Platform, files)
        );
    }

    private string Stage(string version, params (string Name, string Content)[] files) =>
        Stage(version, TestSigner.Default, Platform, Plugins, files);

    private string Stage(
        string version,
        TestSigner signer,
        params (string Name, string Content)[] files
    ) => Stage(version, signer, Platform, Plugins, files);

    private string Stage(
        string version,
        TestSigner signer,
        string platform,
        string directory,
        params (string Name, string Content)[] files
    )
    {
        var staged = Path.Combine(Updates, version);
        foreach (var (name, content) in files)
        {
            var path = StagedManagedPayload.StagedFilePath(staged, directory + name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        var manifest = Encoding.UTF8.GetBytes(
            ManifestText(version, platform, directory, files, _stageDigest, _stageHistoryVersion)
        );
        File.WriteAllBytes(Path.Combine(staged, ManagedPayloadManifest.FileName), manifest);
        File.WriteAllText(
            Path.Combine(staged, ManagedPayloadManifest.SignatureFileName),
            signer.SignMinisign(manifest)
        );
        return staged;
    }

    private static string ManifestText(
        string version,
        string platform,
        params (string Name, string Content)[] files
    ) => ManifestText(version, platform, Plugins, files);

    private static string ManifestText(
        string version,
        string platform,
        string directory,
        (string Name, string Content)[] files,
        string? digest = null,
        int historyVersion = 1
    )
    {
        var builder = new StringBuilder()
            .Append("bpp-managed-payload-manifest 1\n")
            .Append("version ")
            .Append(version)
            .Append('\n')
            .Append("platform ")
            .Append(platform)
            .Append('\n')
            .Append("history-database-user-version ")
            .Append(historyVersion)
            .Append('\n')
            .Append("non-managed-payload-digest ")
            .Append(digest ?? Digest)
            .Append('\n');
        foreach (
            var (name, content) in files.OrderBy(
                file => directory + file.Name,
                StringComparer.Ordinal
            )
        )
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            builder
                .Append("file ")
                .Append(Convert.ToHexStringLower(SHA256.HashData(bytes)))
                .Append(' ')
                .Append(bytes.Length)
                .Append(' ')
                .Append(directory)
                .Append(name)
                .Append('\n');
        }
        return builder.ToString();
    }

    private string InstallPath(string relative) =>
        Path.Combine(new[] { InstallRoot }.Concat(relative.Split('/')).ToArray());

    private void WriteInstall(string relative, string content)
    {
        var path = InstallPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private string ReadInstall(string relative) => TestInputs.Scratch(InstallPath(relative));
}
