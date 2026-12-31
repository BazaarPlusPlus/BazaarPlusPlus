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

    [Fact]
    public void Harmony_audits_every_patch_kind_and_deduplicates()
    {
        var method = typeof(MonoIntegrityTests).GetMethod(
            nameof(Harmony_audits_every_patch_kind_and_deduplicates)
        )!;
        Patch Make(string id) => new(method, 0, id, 400, [], [], false);
        var info = new HarmonyLib.Patches([Make("a")], [Make("b")], [Make("c")], [Make("d")], []);
        Assert.Equal(
            new[] { "a", "b", "c", "d" },
            HarmonyOwnerAudit.Collect([info, null, info]).Order()
        );
        Assert.True(
            MonoIntegrity.IsPreloaderFix(
                "harmony-auto-12-BepInEx.Preloader-BepInEx.Preloader.RuntimeFixes.ConsoleSetOutFix"
            )
        );
        Assert.False(
            MonoIntegrity.IsPreloaderFix(
                "harmony-auto-2-BepInEx.Preloader-BepInEx.Preloader.RuntimeFixes.Other"
            )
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
