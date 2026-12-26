#nullable enable
using BazaarPlusPlus.Game.LegendaryPosition;
using BazaarPlusPlus.GameInterop;
using TheBazaar;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Game.NameOverride;

internal static class NameOverrideUiRefresh
{
    internal static void TryRefreshVisibleHeroBanners()
    {
        var profileName = BppClientCacheBridge.TryGetProfileUsername();
        var displayName = BppClientCacheBridge.TryGetProfileDisplayUsername();
        if (string.IsNullOrWhiteSpace(profileName) || string.IsNullOrWhiteSpace(displayName))
            return;

        var banners = Object.FindObjectsByType<HeroBannerController>(
            UnityEngine.FindObjectsSortMode.None
        );
        if (banners == null || banners.Length == 0)
            return;

        using var pass = new BannerRefreshPass();
        foreach (var banner in banners)
        {
            if (banner == null || !banner.isActiveAndEnabled || banner._heroName == null)
                continue;

            if (
                NameOverrideRules.ShouldRefreshBanner(
                    DesktopRankDisplayService.IsOpponentBanner(banner),
                    profileName,
                    banner._heroName.text,
                    PlayerProfile.MaskedUsername
                )
            )
                banner.SetHeroName(displayName, 0);
        }
    }
}
