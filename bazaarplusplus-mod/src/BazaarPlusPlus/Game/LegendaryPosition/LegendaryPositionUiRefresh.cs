#nullable enable
using System.Reflection;
using BazaarGameShared.TempoNet.Enums;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.Patches;
using HarmonyLib;
using TheBazaar;
using TheBazaar.UI.EndOfRun;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Game.LegendaryPosition;

internal static class LegendaryPositionUiRefresh
{
    private static readonly MethodInfo? UpdateRankMethod = AccessTools.Method(
        typeof(HeroBannerController),
        "UpdateRank",
        [typeof(ERank), typeof(int), typeof(int?)]
    );
    private static readonly MethodInfo? SetLeaderboardPositionMethod = AccessTools.Method(
        typeof(HeroBannerController),
        "SetLeaderboardPosition",
        [typeof(int?)]
    );

    internal static void TryRefreshVisibleDisplays()
    {
        MainMenuRankPlaqueController.RequestRefresh();
        TryRefreshVisibleHeroBanners();
        TryRefreshVisibleEndOfRunRanks();
    }

    internal static void TryRefreshVisibleHeroBanners()
    {
        BppClientCacheBridge.TryGetPlayerRankSnapshot(out _, out _, out var rankEnum);
        BppClientCacheBridge.TryGetPlayerLeaderboardPosition(out var leaderboardPosition);
        var data = DesktopRankDisplayService.ReadMainMenuRankData();
        var division = data?.Division ?? 0;

        var banners = Object.FindObjectsByType<HeroBannerController>(
            UnityEngine.FindObjectsInactive.Include,
            UnityEngine.FindObjectsSortMode.None
        );
        if (banners == null || banners.Length == 0)
            return;

        using var pass = new BannerRefreshPass();
        foreach (var banner in banners)
        {
            if (
                banner == null
                || !banner.isActiveAndEnabled
                || DesktopRankDisplayService.IsOpponentBanner(banner)
            )
                continue;

            if (UpdateRankMethod != null && rankEnum.HasValue)
                UpdateRankMethod.Invoke(banner, [rankEnum.Value, division, leaderboardPosition]);
            else
                SetLeaderboardPositionMethod?.Invoke(banner, [leaderboardPosition]);
        }
    }

    private static void TryRefreshVisibleEndOfRunRanks()
    {
        if (!BppPatchHost.TryGetFeatures(out var features) || features == null)
            return;

        var controllers = Object.FindObjectsByType<EndOfRunRankController>(
            UnityEngine.FindObjectsInactive.Include,
            UnityEngine.FindObjectsSortMode.None
        );
        if (controllers == null || controllers.Length == 0)
            return;

        foreach (var controller in controllers)
        {
            if (controller == null || !controller.isActiveAndEnabled)
                continue;

            var traverse = Traverse.Create(controller);
            var currentRank = traverse.Field("currentRank").GetValue<ERank>();
            var postRunRank = traverse.Field("postRunRank").GetValue<ERank>();
            var currentPosition = traverse.Field("currentLeaderboardPosition").GetValue<int>();
            var postRunPosition = traverse.Field("postRunLeaderboardPosition").GetValue<int>();
            var currentDivision = traverse.Field("currentRankDivision").GetValue<int>();
            var postRunDivision = traverse.Field("postRunRankDivision").GetValue<int>();

            if (currentRank == ERank.Legendary || postRunRank == ERank.Legendary)
            {
                var visiblePosition =
                    currentRank == ERank.Legendary ? currentPosition : postRunPosition;
                features.RankDisplay.ApplyEndOfRunLeaderboardPosition(controller, visiblePosition);
            }
            else
            {
                var visibleDivision = postRunDivision > 0 ? postRunDivision : currentDivision;
                if (visibleDivision > 0)
                    features.RankDisplay.ApplyEndOfRunDivision(controller, visibleDivision);
            }
        }
    }
}
