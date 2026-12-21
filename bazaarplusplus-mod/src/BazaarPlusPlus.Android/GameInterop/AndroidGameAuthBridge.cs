using BazaarPlusPlus.Core.GameAuth;
#if !BPP_ANDROID_BAZAAR_SDK
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2CppCore.Data.Providers;
using Il2CppTheBazaar;
#endif

namespace BazaarPlusPlus.Android.GameInterop;

/// <summary>Reads the official game session credential and client headers via IL2CPP interop on the main thread.</summary>
internal static class AndroidGameAuthBridge
{
    public static BppGameAuthSnapshot? TryRead()
    {
        try
        {
#if BPP_ANDROID_BAZAAR_SDK
            var token = AndroidClientCache.Session?.AccessToken;
            return string.IsNullOrWhiteSpace(token)
                ? null
                : BppGameAuthSnapshot.ForSdk(token.Trim());
#else
            var token = GameInstance.Instance?.AccessTokenProvider?.AccessToken;
            var platform = DataProvider.GetPlatform();
            var flavor = DataProvider.GetClientFlavor().ToString();
            if (
                string.IsNullOrWhiteSpace(token)
                || string.IsNullOrWhiteSpace(platform)
                || string.IsNullOrWhiteSpace(flavor)
            )
            {
                BppLog.DebugEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.game_auth.unavailable"),
                    () => [("has_token", !string.IsNullOrWhiteSpace(token))]
                );
                return null;
            }
            return new BppGameAuthSnapshot(token!.Trim(), platform!.Trim(), flavor!.Trim());
#endif
        }
        catch
        {
            return null;
        }
    }
}
