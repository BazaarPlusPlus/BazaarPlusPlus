#nullable enable
using System.Reflection;
using BazaarPlusPlus.Core.GameAuth;
using HarmonyLib;
using TheBazaar;
using TheBazaar.AppFramework;

namespace BazaarPlusPlus.GameInterop;

/// <summary>Reads the active official game session credential and client headers on the main thread.</summary>
internal static class BppGameAuthBridge
{
    private const BindingFlags AnyStatic =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private const BindingFlags AnyInstance =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private static readonly Type? GameInstanceType = typeof(ClientCache).Assembly.GetType(
        "TheBazaar.GameInstance",
        throwOnError: false
    );

    private static readonly Type? LegacyDataProviderType = AccessTools.TypeByName(
        "Core.Data.Providers.DataProvider"
    );

    private static readonly bool LegacyAuthRuntime =
        (
            GameInstanceType?.GetProperty("AccessTokenProvider", AnyInstance) != null
            || GameInstanceType?.GetField("_accessTokenProvider", AnyInstance) != null
        )
        && LegacyDataProviderType != null;

    private static readonly Type? AccountSessionType = typeof(ClientCache).Assembly.GetType(
        "TheBazaar.Auth.AccountSessionCoordinator",
        throwOnError: false
    );

    private static readonly PropertyInfo? SdkAccessTokenProperty = AccountSessionType?.GetProperty(
        "AccessToken",
        AnyInstance
    );

    public static BppGameAuthSnapshot? TryRead()
    {
        try
        {
            if (LegacyAuthRuntime)
                return TryReadLegacy();

            return TryReadSdk();
        }
        catch
        {
            return null;
        }
    }

    internal static bool HasLegacyAuthRuntime() => LegacyAuthRuntime;

    internal static bool HasSdkAuthRuntime() =>
        AccountSessionType != null && SdkAccessTokenProperty != null;

    private static BppGameAuthSnapshot? TryReadLegacy()
    {
        var token = TryReadAccessToken();
        var platform = TryReadPlatform();
        var flavor = TryReadClientFlavor();
        if (
            string.IsNullOrWhiteSpace(token)
            || string.IsNullOrWhiteSpace(platform)
            || string.IsNullOrWhiteSpace(flavor)
        )
            return null;
        return new BppGameAuthSnapshot(token!.Trim(), platform!.Trim(), flavor!.Trim());
    }

    private static BppGameAuthSnapshot? TryReadSdk()
    {
        if (AccountSessionType == null || SdkAccessTokenProperty == null)
            return null;

        if (
            !Services._serviceMap.TryGetValue(AccountSessionType, out var session)
            || session == null
        )
            return null;

        var token = SdkAccessTokenProperty.GetValue(session, null) as string;
        return string.IsNullOrWhiteSpace(token) ? null : BppGameAuthSnapshot.ForSdk(token!.Trim());
    }

    private static string? TryReadAccessToken()
    {
        var gameInstanceType = AccessTools.TypeByName("TheBazaar.GameInstance");
        if (gameInstanceType == null)
            return null;

        var instance =
            gameInstanceType.GetProperty("Instance", AnyStatic)?.GetValue(null, null)
            ?? gameInstanceType.GetField("Instance", AnyStatic)?.GetValue(null);
        if (instance == null)
            return null;

        var provider =
            gameInstanceType
                .GetProperty("AccessTokenProvider", AnyInstance)
                ?.GetValue(instance, null)
            ?? gameInstanceType.GetField("_accessTokenProvider", AnyInstance)?.GetValue(instance);
        if (provider == null)
            return null;

        var providerType = provider.GetType();
        var token =
            providerType.GetProperty("AccessToken", AnyInstance)?.GetValue(provider, null)
            ?? providerType.GetField("AccessToken", AnyInstance)?.GetValue(provider);
        return token as string;
    }

    private static string? TryReadPlatform()
    {
        var dataProviderType = AccessTools.TypeByName("Core.Data.Providers.DataProvider");
        var method = dataProviderType?.GetMethod(
            "GetPlatform",
            AnyStatic,
            null,
            Type.EmptyTypes,
            null
        );
        return method?.Invoke(null, null) as string;
    }

    private static string? TryReadClientFlavor()
    {
        var dataProviderType = AccessTools.TypeByName("Core.Data.Providers.DataProvider");
        var method = dataProviderType?.GetMethod(
            "GetClientFlavor",
            AnyStatic,
            null,
            Type.EmptyTypes,
            null
        );
        return method?.Invoke(null, null)?.ToString();
    }
}
