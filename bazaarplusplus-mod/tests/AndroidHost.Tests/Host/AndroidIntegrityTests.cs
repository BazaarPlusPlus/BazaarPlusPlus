using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Infrastructure.Integrity;
using BazaarPlusPlus.TestSupport;
using Xunit;
using Code = BazaarPlusPlus.Infrastructure.Integrity.EnvironmentIntegrityReasonCode;

namespace AndroidHost.Tests.Host;

public sealed class AndroidIntegrityTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    public void Dispose() => _root.Delete(true);

    [Fact]
    public void Only_active_payload_files_in_their_own_directory_are_allowed()
    {
        IntegrityInventory.Matches("MelonLoader/Mods", AndroidIntegrity.Mods);
        IntegrityInventory.Matches("MelonLoader/Plugins", AndroidIntegrity.Plugins);
        var mods = _root.CreateSubdirectory("Mods");
        foreach (
            var name in new[]
            {
                ".ds_store",
                "THUMBS.DB",
                "desktop.ini",
                ".gitkeep",
                "BazaarPlusPlus.Android.DLL",
                "Unexpected.dll",
            }
        )
            File.WriteAllText(Path.Combine(mods.FullName, name), "fixture");
        var plugins = _root.CreateSubdirectory("Plugins");
        plugins.CreateSubdirectory("Nested");
        File.WriteAllText(Path.Combine(plugins.FullName, "BazaarPlusPlus.Updater.dll"), "ok");
        Assert.Equal(
            new[] { "Nested", "Unexpected.dll" },
            AndroidIntegrity.UnexpectedFiles(_root.FullName).Order()
        );
    }

    [Fact]
    public void Launch_record_must_match_this_process_and_release()
    {
        var loader = _root.CreateSubdirectory("MelonLoader");
        var user = loader.CreateSubdirectory("UserData");
        using var reader = new StreamReader(
            typeof(AndroidIntegrityTests).Assembly.GetManifestResourceStream(
                "AndroidHost.Tests.launch-record.v1.json"
            )!
        );
        var record = reader.ReadToEnd().Replace("12345", Environment.ProcessId.ToString());
        File.WriteAllText(Path.Combine(user.FullName, "BazaarPlusPlus.launch.json"), record);
        PayloadIntegrityCheckResult Verify(string version) =>
            AndroidIntegrity.Verify(loader.FullName, user.FullName, version);
        Assert.Equal(Code.ManifestMissing, Assert.Single(Verify("6.1.0").Findings).Code);
        Assert.Contains(Verify("6.1.1").Findings, f => f.Code == Code.LaunchRecordUntrusted);
    }

    [Fact]
    public void Loader_and_updater_are_allowed_but_foreign_owners_are_reported()
    {
        var probe = AndroidIntegrity.Create("host.id", "6.1.0", false) with
        {
            Plugins = () => ["BazaarPlusPlus", "BazaarPlusPlus.Updater"],
            UnexpectedFiles = () => [],
            Owners = () => ["host.id", "MelonLoader", "MelonLoader.fake"],
            VerifyPayload = () => new([]),
            IsDevBuild = () => false,
        };
        Assert.Equal(
            new EnvironmentIntegrityFinding(Code.ForeignHarmonyOwner, "MelonLoader.fake"),
            Assert.Single(new EnvironmentIntegrityMonitor(probe).StartupReport.Findings)
        );
    }
}
