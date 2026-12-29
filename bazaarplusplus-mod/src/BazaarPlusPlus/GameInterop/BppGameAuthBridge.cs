#nullable enable
using System.Reflection;
using BazaarPlusPlus.Core.GameAuth;
using TheBazaar;
using TheBazaar.AppFramework;

namespace BazaarPlusPlus.GameInterop;

/// <summary>Reads the active official game session credential and client headers on the main thread.</summary>
internal static class BppGameAuthBridge
{
    private const BindingFlags AnyInstance =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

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
            return TryReadSdk();
        }
        catch
        {
            return null;
        }
    }

    internal static bool HasSdkAuthRuntime() =>
        AccountSessionType != null && SdkAccessTokenProperty != null;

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
}
