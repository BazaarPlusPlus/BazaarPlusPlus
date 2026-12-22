using BazaarPlusPlus.Core.GameAuth;

namespace BazaarPlusPlus.Android.GameInterop;

/// <summary>Reads the official game session credential and client headers via IL2CPP interop on the main thread.</summary>
internal static class AndroidGameAuthBridge
{
    public static BppGameAuthSnapshot? TryRead()
    {
        try
        {
            var token = AndroidClientCache.Session?.AccessToken;
            return string.IsNullOrWhiteSpace(token)
                ? null
                : BppGameAuthSnapshot.ForSdk(token.Trim());
        }
        catch
        {
            return null;
        }
    }
}
