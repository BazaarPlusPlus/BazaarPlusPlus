#nullable enable
#pragma warning disable CS0436
using BazaarPlusPlus.Core.Runtime;
using HarmonyLib;
using UnityEngine;

namespace BazaarPlusPlus.GameInterop;

internal static class GameBuildProbe
{
    public static GameBuildInfo Resolve()
    {
        var rawVersion = string.Empty;
        try
        {
            rawVersion = Application.version ?? string.Empty;
        }
        catch { }

        return GameBuildInfoResolver.Resolve(
            rawVersion,
            ProbeChannel() switch
            {
                "online" => false,
                "staging" or "ptr" => true,
                _ => null,
            }
        );
    }

    internal static string? ProbeChannel()
    {
        try
        {
            var environment = AccessTools.Method(
                typeof(TheBazaar.Config),
                "GetSdkEnvironment",
                System.Type.EmptyTypes
            );
            if (environment == null)
                return AccessTools.Inner(typeof(TheBazaar.Config), "ServerOption") != null
                    ? "ptr"
                    : "online";

            return environment.Invoke(null, null)?.ToString() switch
            {
                "Production" => "online",
                "Staging" => "staging",
                "Ptr" => "ptr",
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    // Read on the Unity main thread because this accesses Application.persistentDataPath.
    public static string? GameDataCacheDirectory()
    {
        try
        {
            return TheBazaar.DataManagement.DataManifestActions.GetCachePath();
        }
        catch
        {
            return null;
        }
    }
}
