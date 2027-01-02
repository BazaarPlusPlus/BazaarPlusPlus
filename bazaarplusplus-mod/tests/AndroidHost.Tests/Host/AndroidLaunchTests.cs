#nullable enable
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Android.Lobby;
using BazaarPlusPlus.Game.Lobby;
using BazaarPlusPlus.Infrastructure.ReleaseManifest;
using BazaarPlusPlus.Infrastructure.SelfUpdate;
using BazaarPlusPlus.ManagedPayload;
using BazaarPlusPlus.Storage.RunLog;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidLaunchTests : IDisposable
{
    internal const int GoldenProcessId = 12345;
    internal const string GoldenRelease = "6.1.0";
    private const string GoldenDigest =
        "b022c26b660889ad3a1026a358432a2857ae3f9f5e5495f04eb21afc14242c09";

    private readonly string _root = Directory
        .CreateTempSubdirectory("bpp-android-launch-")
        .FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    internal static string Golden(Action<JsonObject>? mutate = null)
    {
        using var stream =
            Assembly
                .GetExecutingAssembly()
                .GetManifestResourceStream("AndroidHost.Tests.launch-record.v1.json")
            ?? throw new InvalidOperationException("The Launch Record golden is not embedded.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = reader.ReadToEnd();
        if (mutate == null)
            return text;
        var record = JsonNode.Parse(text)!.AsObject();
        mutate(record);
        return record.ToJsonString();
    }

    internal static AndroidLaunch Launch(string text, string running = GoldenRelease) =>
        AndroidLaunch.From(LaunchRecordReading.Classify(text, GoldenProcessId, running));

    [Fact]
    public void A_normal_record_names_the_running_runtime()
    {
        var launch = Launch(Golden());

        Assert.Equal(LaunchRecordMode.Normal, launch.Reading.Mode);
        Assert.Equal(GoldenDigest, launch.RuntimeDigest);
    }

    [Fact]
    public void No_record_is_a_development_deploy()
    {
        var launch = AndroidLaunch.Read(_root, GoldenRelease);

        Assert.Equal(LaunchRecordMode.Absent, launch.Reading.Mode);
        Assert.Null(launch.RuntimeDigest);
    }

    [Fact]
    public void The_host_reads_its_own_process_s_record_from_user_data()
    {
        File.WriteAllText(
            Path.Combine(_root, "BazaarPlusPlus.launch.json"),
            Golden(record => record["processId"] = Environment.ProcessId)
        );

        var launch = AndroidLaunch.Read(_root, GoldenRelease);

        Assert.Equal(LaunchRecordMode.Normal, launch.Reading.Mode);
        Assert.Equal(GoldenDigest, launch.RuntimeDigest);
    }

    public static TheoryData<string, string, string, bool> UntrustedRecords =>
        new()
        {
            {
                "process_mismatch",
                Golden(record => record["processId"] = 54321),
                GoldenRelease,
                false
            },
            { "release_mismatch", Golden(), "6.0.2", true },
            {
                "schema_unknown",
                Golden(record => record["schemaVersion"] = 2),
                GoldenRelease,
                false
            },
            { "invalid", Golden(record => record["mode"] = "compatibility"), GoldenRelease, false },
            { "invalid_json", "{", GoldenRelease, false },
        };

    [Theory]
    [MemberData(nameof(UntrustedRecords))]
    public void An_untrusted_record_is_only_classified(
        string reason,
        string text,
        string running,
        bool keepsRuntime
    )
    {
        var launch = Launch(text, running);

        Assert.Equal(LaunchRecordMode.Untrusted, launch.Reading.Mode);
        Assert.Equal(reason, launch.Reading.Reason);
        Assert.Equal(keepsRuntime ? GoldenDigest : null, launch.RuntimeDigest);
    }

    [Fact]
    public void A_record_file_the_app_did_not_write_is_untrusted()
    {
        File.WriteAllText(
            Path.Combine(_root, "BazaarPlusPlus.launch.json"),
            new string(' ', 65 * 1024)
                + Golden(record => record["processId"] = Environment.ProcessId)
        );

        var launch = AndroidLaunch.Read(_root, GoldenRelease);

        Assert.Equal(LaunchRecordMode.Untrusted, launch.Reading.Mode);
        Assert.Null(launch.RuntimeDigest);
    }

    [Fact]
    public void Self_update_across_history_schemas_requires_the_running_digest_and_restarts_from_app()
    {
        var installRoot = Path.Combine(_root, "files");
        var dataRoot = Path.Combine(installRoot, "BazaarPlusPlusV7");
        WriteInstalledManifest(installRoot, new string('a', 64));
        var release = Release(GoldenDigest);
        var result = ReleaseManifestFetchResult.Success("6.1.1", release);

        var inApp = AndroidVersionCheck.CreateSelfUpdate(installRoot, dataRoot, GoldenDigest);
        Assert.False(inApp.StagesManagedPayload);
        var evaluation = inApp.Evaluate("6.1.0", result);
        Assert.Equal(SelfUpdateDecision.Stage, evaluation.Decision);
        inApp.Apply(evaluation);
        Assert.Equal(
            MainMenuUpdateStatus.RestartFromApp,
            MainMenuVersionUpdateState.Current.Status
        );
        Assert.False(Directory.Exists(SelfUpdatePaths.Updates(dataRoot)));

        var outside = AndroidVersionCheck.CreateSelfUpdate(installRoot, dataRoot, null);
        var manual = outside.Evaluate("6.1.0", result);
        Assert.Equal(SelfUpdateDecision.ManualUpdate, manual.Decision);
        outside.Apply(manual);
        Assert.Equal(MainMenuUpdateStatus.ManualUpdate, MainMenuVersionUpdateState.Current.Status);
    }

    [Fact]
    public void A_6_9_x_android_runtime_encountering_a_7_0_0_release_resolves_to_manual_update()
    {
        var installRoot = Path.Combine(_root, "files-69x");
        var v6DataRoot = Path.Combine(installRoot, "BazaarPlusPlusV6");
        var v6RuntimeDigest = new string('6', 64);
        var v7RuntimeDigest = new string('7', 64);
        WriteInstalledManifest(installRoot, v6RuntimeDigest, version: "6.9.9", historyVersion: 2);
        var release700 = new ManagedPayloadRelease(
            "7.0.0",
            new Uri("https://cdn.example/7.0.0.zip"),
            10,
            new string('b', 64),
            "sig",
            1,
            v7RuntimeDigest
        );
        var result = ReleaseManifestFetchResult.Success("7.0.0", release700);

        MainMenuVersionUpdateState.SetStatus(MainMenuUpdateStatus.None);
        var inApp = AndroidVersionCheck.CreateSelfUpdate(installRoot, v6DataRoot, v6RuntimeDigest);
        var evaluation = inApp.Evaluate("6.9.9", result);
        Assert.Equal(SelfUpdateDecision.ManualUpdate, evaluation.Decision);
        inApp.Apply(evaluation);
        Assert.Equal(MainMenuUpdateStatus.ManualUpdate, MainMenuVersionUpdateState.Current.Status);
        Assert.False(Directory.Exists(SelfUpdatePaths.Updates(v6DataRoot)));
    }

    [Theory]
    [InlineData(SelfUpdateDecision.UpToDate, MainMenuUpdateStatus.None)]
    [InlineData(SelfUpdateDecision.ManualUpdate, MainMenuUpdateStatus.ManualUpdate)]
    [InlineData(SelfUpdateDecision.Staged, MainMenuUpdateStatus.RestartToUpdate)]
    [InlineData(SelfUpdateDecision.Stage, MainMenuUpdateStatus.RestartFromApp)]
    public void A_host_that_does_not_stage_never_downloads(
        SelfUpdateDecision decision,
        MainMenuUpdateStatus status
    )
    {
        Assert.Equal(status, MainMenuSelfUpdate.StatusFor(decision, hostStages: false));
        Assert.Null(MainMenuSelfUpdate.StatusFor(SelfUpdateDecision.Stage, hostStages: true));
    }

    private static ManagedPayloadRelease Release(string digest) =>
        new(
            "6.1.1",
            new Uri("https://cdn.example/6.1.1.zip"),
            10,
            new string('b', 64),
            "sig",
            RunLogSchema.LocalDatabaseSchemaVersion + 1,
            digest
        );

    private static void WriteInstalledManifest(
        string installRoot,
        string digest,
        string version = "6.1.0",
        int? historyVersion = null
    )
    {
        var path = SelfUpdatePaths.InstalledManifest(installRoot, SelfUpdateHost.Android);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            "bpp-managed-payload-manifest 1\n"
                + $"version {version}\n"
                + "platform android-aarch64\n"
                + $"history-database-user-version {historyVersion ?? RunLogSchema.LocalDatabaseSchemaVersion}\n"
                + $"non-managed-payload-digest {digest}\n"
                + $"file {new string('c', 64)} 1 MelonLoader/Mods/BazaarPlusPlus.dll\n"
        );
    }
}
