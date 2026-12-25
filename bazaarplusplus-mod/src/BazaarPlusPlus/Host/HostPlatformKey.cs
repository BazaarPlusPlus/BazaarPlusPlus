#nullable enable
using System.Runtime.InteropServices;
using BazaarPlusPlus.Infrastructure.ReleaseManifest;

namespace BazaarPlusPlus.Host;

internal static class HostPlatformKey
{
    public const string Ios = "ios-aarch64";

    private static string? _override;

    // RuntimeInformation instead of UnityEngine.Application.platform: the HTTP clients that read
    // this are created in static initializers that test processes run without a Unity runtime.
    private static readonly string? Detected =
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? ReleaseManifestEndpoints.MacPlatformKey
        : RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? ReleaseManifestEndpoints.WindowsPlatformKey
        : null;

    public static string? Current => _override ?? Detected;

    public static bool IsIos => string.Equals(_override, Ios, StringComparison.Ordinal);

    /// <summary>Called by the iOS host before startup; the port's Mono reports macOS.</summary>
    public static void UseIos() => _override = Ios;

    internal static void ResetForTests() => _override = null;
}
