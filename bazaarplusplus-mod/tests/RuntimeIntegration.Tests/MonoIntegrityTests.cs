using System.Reflection;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Infrastructure.Integrity;
using BazaarPlusPlus.TestSupport;
using HarmonyLib;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class MonoIntegrityTests
{
    [Fact]
    public void Desktop_inventory_matches_active_payload()
    {
        IntegrityInventory.Matches("BepInEx/plugins", MonoIntegrity.Plugins);
        IntegrityInventory.Matches("BepInEx/patchers", MonoIntegrity.Patchers);
    }

    [Fact]
    public void Desktop_allows_only_its_plugin_and_known_loader_fixes()
    {
        var probe = MonoIntegrity.Desktop() with
        {
            Plugins = () => ["BazaarPlusPlus", "other.plugin"],
            UnexpectedFiles = () => [],
            Owners = () =>
                [
                    "BazaarPlusPlus",
                    "com.bepinex.xtermfix",
                    "com.bepis.bepinex.tracefix",
                    "org.bepinex.fixes.harmonyinterop",
                    "foreign.owner",
                ],
            IsDevBuild = () => false,
            VerifyPayload = () => new([]),
        };
        Assert.Equal(
            new EnvironmentIntegrityFinding[]
            {
                new(EnvironmentIntegrityReasonCode.ExtraLoaderPlugin, "other.plugin"),
                new(EnvironmentIntegrityReasonCode.ForeignHarmonyOwner, "foreign.owner"),
            },
            new EnvironmentIntegrityMonitor(probe).StartupReport.Findings
        );
    }

    [Fact]
    public void Scans_both_directories_and_reports_only_unexpected_basenames()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var plugins = root.CreateSubdirectory("plugins");
            foreach (
                var name in new[]
                {
                    ".DS_Store",
                    "Thumbs.db",
                    "desktop.ini",
                    ".gitkeep",
                    "BAZAARPLUSPLUS.dll",
                    "Other.dll",
                    "System.Memory.dll",
                }
            )
                File.WriteAllText(Path.Combine(plugins.FullName, name), "fixture");
            plugins.CreateSubdirectory("Nested");
            var patchers = root.CreateSubdirectory("patchers");
            File.WriteAllText(Path.Combine(patchers.FullName, "BazaarPlusPlus.Updater.dll"), "ok");
            File.WriteAllText(
                Path.Combine(patchers.FullName, "BazaarPlusPlus.dll"),
                "wrong directory"
            );
            Assert.Equal(
                new[] { "BazaarPlusPlus.dll", "Nested", "Other.dll", "System.Memory.dll" },
                MonoIntegrity.UnexpectedFiles(root.FullName).Order()
            );
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData("Unknown.dll")]
    [InlineData("Unknown.dylib")]
    public void Optional_files_are_clean_and_unknown_files_are_dirty(string unknown)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var plugins = root.CreateSubdirectory("plugins");
            foreach (var file in new[] { "BppAttest.dll", "libBppAttest.dylib" })
                File.WriteAllText(Path.Combine(plugins.FullName, file), "optional");
            var probe = MonoIntegrity.Desktop() with
            {
                Plugins = () => [],
                UnexpectedFiles = () => MonoIntegrity.UnexpectedFiles(root.FullName),
                Owners = () => [],
                IsDevBuild = () => false,
                VerifyPayload = () => new([], true),
            };
            Assert.Equal(
                EnvironmentIntegrityVerdict.Clean,
                new EnvironmentIntegrityMonitor(probe).StartupReport.Verdict
            );
            File.WriteAllText(Path.Combine(plugins.FullName, unknown), "unknown");
            var report = new EnvironmentIntegrityMonitor(probe).StartupReport;
            Assert.Equal(EnvironmentIntegrityVerdict.Dirty, report.Verdict);
            Assert.Equal(
                new EnvironmentIntegrityFinding(
                    EnvironmentIntegrityReasonCode.ExtraPluginFile,
                    unknown
                ),
                Assert.Single(report.Findings)
            );
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void Harmony_audits_every_patch_kind_and_deduplicates()
    {
        var method = typeof(MonoIntegrityTests).GetMethod(
            nameof(Harmony_audits_every_patch_kind_and_deduplicates)
        )!;
        Patch Make(string id) => new(method, 0, id, 400, [], [], false);
        var info = new HarmonyLib.Patches(
            [Make("a")],
            [Make("b")],
            [Make("c")],
            [Make("d")],
            [Make("e")]
        );
        Assert.Equal(
            new[] { "a", "b", "c", "d", "e" },
            HarmonyOwnerAudit.Collect([info, null, info]).Order()
        );
        Assert.Empty(HarmonyOwnerAudit.Collect([info], _ => true));
    }

    private const string WindowsOwner = "harmony-auto-71be671c-39b4-4ab5-ac98-b10eaf7ef275";
    private const string ConsoleFix = "BepInEx.Preloader.RuntimeFixes.ConsoleSetOutFix";
    private const string UnityFix = "BepInEx.Preloader.RuntimeFixes.UnityPatches";

    private static Patch PreloaderPatch(string owner, string type)
    {
        var path = typeof(MonoIntegrityTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "BppPayloadRoot")
            .Value!;
        var platform = owner == WindowsOwner ? "windows" : "macos";
        var assembly = Assembly.LoadFile(
            Path.GetFullPath(Path.Combine(path, platform, "BepInEx/core/BepInEx.Preloader.dll"))
        );
        var method = assembly
            .GetType(type, true)!
            .GetMethods(
                BindingFlags.Static
                    | BindingFlags.Public
                    | BindingFlags.NonPublic
                    | BindingFlags.DeclaredOnly
            )
            .First();
        return new(method, 0, owner, 400, [], [], false);
    }

    [Theory]
    [InlineData("harmony-auto-101-BepInEx.Preloader-" + ConsoleFix, ConsoleFix)]
    [InlineData("harmony-auto-102-BepInEx.Preloader-" + UnityFix, UnityFix)]
    [InlineData(WindowsOwner, ConsoleFix)]
    [InlineData(WindowsOwner, UnityFix)]
    public void Auto_owners_accept_preloader_methods_on_both_platforms(string owner, string type)
    {
        Assert.True(MonoIntegrity.IsPreloaderFix(PreloaderPatch(owner, type)));
        Assert.True(MonoIntegrity.IsPreloaderType("BepInEx.Preloader", type + "+Nested"));
        Assert.False(MonoIntegrity.IsPreloaderType("Other", type));
        Assert.False(MonoIntegrity.IsPreloaderType("BepInEx.Preloader", type + "Other"));
    }

    [Fact]
    public void Only_auto_owners_with_a_known_declaring_type_are_exempt()
    {
        Assert.False(MonoIntegrity.IsPreloaderFix(PreloaderPatch("other", UnityFix)));
        Assert.False(MonoIntegrity.IsPreloaderType(null, null));
        Assert.False(MonoIntegrity.IsPreloaderType("BepInEx.Preloader", null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_foreign_patch_disqualifies_the_entire_owner(bool mixed)
    {
        var method = typeof(MonoIntegrityTests).GetMethod(
            nameof(A_foreign_patch_disqualifies_the_entire_owner)
        )!;
        var foreign = new Patch(method, 0, WindowsOwner, 400, [], [], false);
        var info = new HarmonyLib.Patches(
            mixed ? [PreloaderPatch(WindowsOwner, ConsoleFix)] : [],
            [],
            [],
            [],
            [foreign]
        );
        AssertForeign(HarmonyOwnerAudit.Collect([info], MonoIntegrity.IsPreloaderFix));
    }

    [Fact]
    public void An_unaccounted_owner_is_foreign() =>
        AssertForeign(
            HarmonyOwnerAudit.ReportedOwners([WindowsOwner], [], MonoIntegrity.IsPreloaderFix)
        );

    private static void AssertForeign(IEnumerable<string> owners)
    {
        var probe = MonoIntegrity.Desktop() with
        {
            Plugins = () => [],
            UnexpectedFiles = () => [],
            Owners = () => owners,
            IsDevBuild = () => false,
            VerifyPayload = () => new([]),
        };
        Assert.Equal(
            new EnvironmentIntegrityFinding(
                EnvironmentIntegrityReasonCode.ForeignHarmonyOwner,
                WindowsOwner
            ),
            Assert.Single(new EnvironmentIntegrityMonitor(probe).StartupReport.Findings)
        );
    }

    [Fact]
    public void Embedded_ios_needs_no_loader_or_manifest_but_rejects_desktop_owners()
    {
        var probe = MonoIntegrity.Ios() with
        {
            IsDevBuild = () => false,
            Owners = () => ["BazaarPlusPlus"],
        };
        var clean = new EnvironmentIntegrityMonitor(probe).StartupReport;
        Assert.Equal(EnvironmentIntegrityVerdict.Clean, clean.Verdict);
        Assert.False(clean.HasMinisignVerification);
        var foreign = new EnvironmentIntegrityMonitor(
            probe with
            {
                Owners = () => ["com.bepis.bepinex.tracefix"],
            }
        );
        Assert.Equal(
            EnvironmentIntegrityReasonCode.ForeignHarmonyOwner,
            Assert.Single(foreign.StartupReport.Findings).Code
        );
    }
}
