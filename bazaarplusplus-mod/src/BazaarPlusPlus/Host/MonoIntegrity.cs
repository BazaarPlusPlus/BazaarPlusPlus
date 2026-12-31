using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Integrity;
using BepInEx;
using BepInEx.Bootstrap;

namespace BazaarPlusPlus.Host;

internal static class MonoIntegrity
{
    internal static readonly string[] Plugins =
    [
        "BazaarPlusPlus.dll",
        "BazaarPlusPlus.Core.dll",
        "BazaarPlusPlus.ModApi.dll",
        "BazaarPlusPlus.Storage.dll",
        "BazaarPlusPlus.version",
        "BazaarPlusPlus.history-database.json",
        "BazaarPlusPlus.managed-manifest.txt",
        "BazaarPlusPlus.managed-manifest.txt.minisig",
        "Microsoft.Data.Sqlite.dll",
        "SQLitePCLRaw.batteries_v2.dll",
        "SQLitePCLRaw.core.dll",
        "SQLitePCLRaw.provider.e_sqlite3.dll",
        "libe_sqlite3.dylib",
        "e_sqlite3.dll",
        "libBppMacAudio.dylib",
        "BppAttest.dll",
        "libBppAttest.dylib",
    ];
    internal static readonly string[] Patchers = ["BazaarPlusPlus.Updater.dll"];

    internal static EnvironmentIntegrityProbe Desktop() =>
        new(
            HostPlatformKey.Current ?? "desktop",
            BppPluginVersion.Current,
            [MyPluginInfo.PLUGIN_GUID],
            () => Chainloader.PluginInfos.Keys,
            () => UnexpectedFiles(Paths.BepInExRootPath),
            [
                MyPluginInfo.PLUGIN_GUID,
                // Explicit Harmony IDs from BepInEx.Preloader.RuntimeFixes.
                "com.bepinex.xtermfix",
                "org.bepinex.fixes.harmonyinterop",
                "com.bepis.bepinex.tracefix",
            ],
            () => HarmonyOwnerAudit.Read().Where(owner => !IsPreloaderFix(owner)),
            () =>
                new ManagedPayloadIntegrityVerifier().Verify(
                    Paths.GameRootPath,
                    BppPluginVersion.Current
                ),
            () => DebugBuild
        );

    internal static IEnumerable<string> UnexpectedFiles(string root) =>
        PluginDirectory
            .Unexpected(Path.Combine(root, "plugins"), Plugins)
            .Concat(PluginDirectory.Unexpected(Path.Combine(root, "patchers"), Patchers));

    // BepInEx.Preloader.RuntimeFixes calls Harmony.CreateAndPatchAll(Type) for these two
    // fixes. HarmonyX inserts a process-local counter before the assembly and full type name.
    internal static bool IsPreloaderFix(string owner)
    {
        const string prefix = "harmony-auto-";
        if (!owner.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        var end = owner.IndexOf('-', prefix.Length);
        return end > prefix.Length
            && owner.Substring(prefix.Length, end - prefix.Length).All(char.IsDigit)
            && owner.Substring(end)
                is "-BepInEx.Preloader-BepInEx.Preloader.RuntimeFixes.ConsoleSetOutFix"
                    or "-BepInEx.Preloader-BepInEx.Preloader.RuntimeFixes.UnityPatches";
    }

    internal static EnvironmentIntegrityProbe Ios() =>
        new(
            HostPlatformKey.Ios,
            BppPluginVersion.Current,
            [],
            () => [],
            () => [],
            [MyPluginInfo.PLUGIN_GUID],
            HarmonyOwnerAudit.Read,
            // The embedded payload is covered by the app signature, without a managed manifest.
            () => new([]),
            () =>
                DebugBuild
                || UnityEngine.Application.isEditor
                || !string.IsNullOrEmpty(
                    Environment.GetEnvironmentVariable("SIMULATOR_DEVICE_NAME")
                )
        );

#if DEBUG
    private const bool DebugBuild = true;
#else
    private const bool DebugBuild = false;
#endif
}
