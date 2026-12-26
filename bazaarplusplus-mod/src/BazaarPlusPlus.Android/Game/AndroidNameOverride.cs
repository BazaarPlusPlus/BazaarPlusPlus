using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Game.LegendaryPosition;
using BazaarPlusPlus.Game.NameOverride;
using Il2Cpp;
using Il2CppTheBazaar;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Android.Game;

internal static class AndroidNameOverride
{
    public static void TryRefreshVisibleHeroBanners()
    {
        var profileName = AndroidClientCache.TryGetProfileUsername();
        var displayName = AndroidClientCache.TryGetProfileDisplayUsername();
        if (string.IsNullOrWhiteSpace(profileName) || string.IsNullOrWhiteSpace(displayName))
            return;

        using var pass = new BannerRefreshPass();
        foreach (
            var banner in Object.FindObjectsByType<HeroBannerController>(FindObjectsSortMode.None)
        )
        {
            if (
                banner == null
                || banner.WasCollected
                || !banner.isActiveAndEnabled
                || banner._heroName == null
            )
                continue;
            if (
                NameOverrideRules.ShouldRefreshBanner(
                    IsOpponent(banner),
                    profileName,
                    banner._heroName.text,
                    PlayerProfile.MaskedUsername
                )
            )
                banner.SetHeroName(displayName, 0);
        }
    }

    // PvP sets both names through SetHeroName. The opponent can also be called Anonymous.
    public static bool IsOpponent(HeroBannerController banner)
    {
        if (banner == null || banner.WasCollected)
            return false;
        return BannerRefreshPass.IsOpponent(banner.GetInstanceID(), CollectOpponentBannerIds);
    }

    private static HashSet<int> CollectOpponentBannerIds()
    {
        var ids = new HashSet<int>();
        foreach (
            var transition in Object.FindObjectsByType<SearchOpponentTransition>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None
            )
        )
        {
            if (transition == null || transition.WasCollected)
                continue;
            var view = transition._opponentView;
            if (view == null || view.WasCollected)
                continue;
            var opponent = view._bannerController;
            if (opponent != null && !opponent.WasCollected)
                ids.Add(opponent.GetInstanceID());
        }
        return ids;
    }
}
