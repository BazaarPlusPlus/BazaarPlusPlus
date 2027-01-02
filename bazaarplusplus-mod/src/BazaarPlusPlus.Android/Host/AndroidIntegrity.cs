using BazaarPlusPlus.Infrastructure.Integrity;
using BazaarPlusPlus.Infrastructure.ReleaseManifest;
using BazaarPlusPlus.ManagedPayload;
using MelonLoader;
using MelonLoader.Utils;

namespace BazaarPlusPlus.Android.Host;

internal static partial class AndroidIntegrity
{
    internal static EnvironmentIntegrityProbe Create(string owner, string version, bool devLogin) =>
        new(
            ReleaseManifestEndpoints.AndroidPlatformKey,
            version,
            ["BazaarPlusPlus", "BazaarPlusPlus.Updater"],
            // LemonLoader 1.1 registers both MelonMod and MelonPlugin in MelonBase.
            () => MelonBase.RegisteredMelons.Select(melon => melon.Info.Name),
            () => UnexpectedFiles(MelonEnvironment.MelonBaseDirectory),
            // LemonLoader 1.1 Core.HarmonyInstance patches e.g. DotnetModHandlerRedirectionFix.
            [owner, "MelonLoader"],
            () =>
                HarmonyLib
                    .Harmony.GetAllPatchedMethods()
                    .SelectMany(method =>
                        HarmonyLib.Harmony.GetPatchInfo(method)?.Owners.AsEnumerable() ?? []
                    )
                    .Distinct(StringComparer.Ordinal),
            () =>
                Verify(
                    MelonEnvironment.MelonBaseDirectory,
                    MelonEnvironment.UserDataDirectory,
                    version
                ),
#if DEBUG
            () => true
#else
            () => devLogin
#endif
        );

    internal static IEnumerable<string> UnexpectedFiles(string root) =>
        PluginDirectory
            .Unexpected(Path.Combine(root, "Mods"), Mods)
            .Concat(PluginDirectory.Unexpected(Path.Combine(root, "Plugins"), Plugins));

    internal static PayloadIntegrityCheckResult Verify(
        string root,
        string userData,
        string version
    ) =>
        new ManagedPayloadIntegrityVerifier().VerifyAndroid(
            AndroidPaths.InstallRoot(root),
            version,
            LaunchRecord.PathIn(userData),
            Environment.ProcessId
        );
}
