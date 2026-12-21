using Il2CppInterop.Runtime;
using Il2CppTheBazaar;
#if BPP_ANDROID_BAZAAR_SDK
using System.Globalization;
using Il2CppTheBazaar.AppFramework;
using Il2CppTheBazaar.Auth;
#else
using Il2CppBazaarGameShared.TempoNet.Models;
#endif

namespace BazaarPlusPlus.Android.GameInterop;

internal static class AndroidClientCache
{
#if BPP_ANDROID_BAZAAR_SDK
    internal static AccountSessionCoordinator? Session =>
        Services.TryGet<AccountSessionCoordinator>(out _);
#endif

    public static string? TryGetProfileAccountId()
    {
        try
        {
#if BPP_ANDROID_BAZAAR_SDK
            // The SDK leaves PlayerProfile.AccountId at Guid.Empty.
            var session = Session;
            var id = session == null ? null : AndroidGameIds.Unboxed(() => session.AccountId);
            return id is > 0 ? id.Value.ToString(CultureInfo.InvariantCulture) : null;
#else
            var profile = ClientCache.Profile;
            if (profile == null || !profile.HasData)
                return null;
            var accountId = profile.Value?.AccountId.ToString();
            return string.IsNullOrWhiteSpace(accountId) ? null : accountId;
#endif
        }
        catch
        {
            return null;
        }
    }

    public static string? TryGetProfileUsername() => TryGetProfileName(display: false);

    public static string? TryGetProfileDisplayUsername() => TryGetProfileName(display: true);

    private static string? TryGetProfileName(bool display)
    {
        try
        {
            var profile = ClientCache.Profile;
            if (profile == null || !profile.HasData)
                return null;
            var username = display ? profile.Value?.GetDisplayUsername() : profile.Value?.Username;
            return string.IsNullOrWhiteSpace(username) ? null : username;
        }
        catch
        {
            return null;
        }
    }

    public static bool TryGetRank(out string? rank, out int? rating)
    {
        rank = null;
        rating = null;
        try
        {
#if BPP_ANDROID_BAZAAR_SDK
            var session = Session;
            var standing = session?.RankStanding;
            if (standing != null && standing.Rank != Il2CppBazaar.Rank.Unknown)
                rank = standing.Rank.ToString();
            rating = session?.RatingRanking?.Score;
#else
            var observable = ClientCache.Rank;
            if (observable == null || !observable.HasData)
                return false;
            var response = observable.Value;
            rank = response.Rank.ToString();
            rating = response.Rating;
#endif
            return !string.IsNullOrWhiteSpace(rank) || rating.HasValue;
        }
        catch
        {
            rank = null;
            rating = null;
            return false;
        }
    }

    // The end-of-run screen refreshes the cached rank after the server applies the Run's rating
    // change.
    public static IDisposable SubscribeRankRefreshed(Action<string?, int?> onRefreshed)
    {
#if BPP_ANDROID_BAZAAR_SDK
        // Profile-only updates must not complete the run with its pre-sync score. Compare
        // native instances because two managed proxies can wrap the same ranking.
        var previous = Session?.RatingRanking;
        var listener =
            DelegateSupport.ConvertDelegate<Il2CppSystem.Action<PlayerProfile>>(
                new Action<PlayerProfile>(_ =>
                {
                    var ranking = Session?.RatingRanking;
                    if (previous?.Pointer == ranking?.Pointer)
                        return;
                    previous = ranking;
                    if (ranking != null && TryGetRank(out var rank, out var rating))
                        onRefreshed(rank, rating);
                })
            ) ?? throw new InvalidOperationException("Il2CppInterop returned no delegate.");
        var observable = ClientCache.Profile;
#else
        var listener =
            DelegateSupport.ConvertDelegate<Il2CppSystem.Action<PlayerRankResponse>>(
                new Action<PlayerRankResponse>(response =>
                    onRefreshed(response.Rank.ToString(), response.Rating)
                )
            ) ?? throw new InvalidOperationException("Il2CppInterop returned no delegate.");
        var observable = ClientCache.Rank;
#endif
        observable.Subscribe(listener);
        return new RankSubscription(() => observable.Unsubscribe(listener));
    }

    private sealed class RankSubscription(Action unsubscribe) : IDisposable
    {
        public void Dispose() => unsubscribe();
    }
}
