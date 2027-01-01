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
            () => HarmonyOwnerAudit.Read(IsPreloaderFix),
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

    internal static bool IsPreloaderFix(HarmonyLib.Patch patch)
    {
        if (!patch.owner.StartsWith("harmony-auto-", StringComparison.Ordinal))
            return false;
        var type = patch.PatchMethod?.DeclaringType;
        return IsPreloaderType(type?.Assembly.GetName().Name, type?.FullName);
    }

    internal static bool IsPreloaderType(string? assembly, string? name)
    {
        const string console = "BepInEx.Preloader.RuntimeFixes.ConsoleSetOutFix";
        const string unity = "BepInEx.Preloader.RuntimeFixes.UnityPatches";
        return assembly == "BepInEx.Preloader"
            && name != null
            && (
                name is console or unity
                || name.StartsWith(console + "+", StringComparison.Ordinal)
                || name.StartsWith(unity + "+", StringComparison.Ordinal)
            );
    }

    internal static EnvironmentIntegrityProbe Ios() =>
        new(
            HostPlatformKey.Ios,
            BppPluginVersion.Current,
            [],
            () => [],
            () => [],
            [MyPluginInfo.PLUGIN_GUID],
            () => HarmonyOwnerAudit.Read(),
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
