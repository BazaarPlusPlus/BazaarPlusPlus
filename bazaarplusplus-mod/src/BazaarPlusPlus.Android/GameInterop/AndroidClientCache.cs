using System.Globalization;
using Il2CppInterop.Runtime;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;
using Il2CppTheBazaar.Auth;

namespace BazaarPlusPlus.Android.GameInterop;

internal static class AndroidClientCache
{
    internal static AccountSessionCoordinator? Session =>
        Services.TryGet<AccountSessionCoordinator>(out _);

    public static string? TryGetProfileAccountId()
    {
        try
        {
            // The SDK leaves PlayerProfile.AccountId at Guid.Empty.
            var session = Session;
            var id = session == null ? null : AndroidGameIds.Unboxed(() => session.AccountId);
            return id is > 0 ? id.Value.ToString(CultureInfo.InvariantCulture) : null;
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
            var session = Session;
            var standing = session?.RankStanding;
            if (standing != null && standing.Rank != Il2CppBazaar.Rank.Unknown)
                rank = standing.Rank.ToString();
            rating = session?.RatingRanking?.Score;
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
        observable.Subscribe(listener);
        return new RankSubscription(() => observable.Unsubscribe(listener));
    }

    private sealed class RankSubscription(Action unsubscribe) : IDisposable
    {
        public void Dispose() => unsubscribe();
    }
}
