#pragma warning disable CS0436
#nullable enable
using System.Reflection;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.TempoNet.Enums;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.GameInterop;
using HarmonyLib;
using TheBazaar;
using TheBazaar.UI.EndOfRun;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Game.LegendaryPosition;

internal sealed class DesktopRankDisplayService
{
    private static readonly FieldInfo? OpponentViewField = AccessTools.Field(
        typeof(SearchOpponentTransition),
        "_opponentView"
    );
    private static readonly FieldInfo? RankDivisionField = AccessTools.Field(
        typeof(HeroBannerController),
        "_rankDivisionLabel"
    );
    private static readonly FieldInfo? LeaderboardPositionField = AccessTools.Field(
        typeof(HeroBannerController),
        "_leaderboardPositionLabel"
    );

    private readonly BppSettings _config;

    internal DesktopRankDisplayService(BppSettings config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    internal LegendaryPositionDisplayMode Mode => _config.LegendaryPositionDisplayModeConfig.Value;

    internal static bool IsOpponentBanner(HeroBannerController banner)
    {
        if (banner == null)
            return false;
        var transitions = Object.FindObjectsByType<SearchOpponentTransition>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None
        );
        if (transitions == null || transitions.Length == 0)
            return false;
        var bannerId = banner.GetInstanceID();
        foreach (var transition in transitions)
        {
            if (transition == null)
                continue;
            var opponentView = OpponentViewField?.GetValue(transition);
            if (opponentView == null)
                continue;
            var opponentBanner = Traverse
                .Create(opponentView)
                .Field("_bannerController")
                .GetValue<HeroBannerController>();
            if (opponentBanner != null && opponentBanner.GetInstanceID() == bannerId)
                return true;
        }
        return false;
    }

    internal void ApplyHeroBannerRank(
        HeroBannerController banner,
        ERank rank,
        int division,
        int? leaderboardPosition
    )
    {
        if (banner == null || IsOpponentBanner(banner))
            return;

        var mode = Mode;
        var isLegendary = rank == ERank.Legendary;
        var label = isLegendary
            ? LeaderboardPositionField?.GetValue(banner) as TMP_Text
            : RankDivisionField?.GetValue(banner) as TMP_Text;
        if (label == null)
            return;

        var data = ReadMainMenuRankData();
        var formatted = RankDisplayFormatter.FormatBannerLabel(
            mode,
            data,
            label.text,
            leaderboardPosition,
            division,
            isLegendary
        );
        label.text = formatted;
        label.gameObject.SetActive(RankDisplayFormatter.ShouldShowRankLabel(mode, formatted));
    }

    internal void ApplyHeroBannerLeaderboardPosition(
        HeroBannerController banner,
        int? leaderboardPosition
    )
    {
        if (banner == null || IsOpponentBanner(banner))
            return;

        var label = LeaderboardPositionField?.GetValue(banner) as TMP_Text;
        if (label == null)
            return;

        var mode = Mode;
        var data = ReadMainMenuRankData();
        var formatted = RankDisplayFormatter.FormatBannerLabel(
            mode,
            data,
            label.text,
            leaderboardPosition,
            fallbackDivision: 0,
            isLegendary: true
        );
        label.text = formatted;
        label.gameObject.SetActive(RankDisplayFormatter.ShouldShowRankLabel(mode, formatted));
    }

    internal void ApplyHeroBannerDivision(HeroBannerController banner, int division)
    {
        if (banner == null || IsOpponentBanner(banner))
            return;

        var label = RankDivisionField?.GetValue(banner) as TMP_Text;
        if (label == null)
            return;

        var mode = Mode;
        var data = ReadMainMenuRankData();
        var formatted = RankDisplayFormatter.FormatBannerLabel(
            mode,
            data,
            label.text,
            fallbackPosition: null,
            fallbackDivision: division,
            isLegendary: false
        );
        label.text = formatted;
        label.gameObject.SetActive(RankDisplayFormatter.ShouldShowRankLabel(mode, formatted));
    }

    internal void ApplyEndOfRunLeaderboardPosition(EndOfRunRankController controller, int? position)
    {
        if (controller == null)
            return;

        var mode = Mode;
        var data = ReadEndOfRunRankData();
        var formatted = RankDisplayFormatter.FormatEndOfRunLabel(
            mode,
            data,
            currentText: null,
            fallbackPosition: position,
            fallbackDivision: 0,
            isLegendary: true
        );
        SetRankDisplayLabel(controller, "bigDisplay", formatted);
        SetRankDisplayLabel(controller, "currentDisplay", formatted);
        SetRankDisplayLabel(controller, "nextDisplay", formatted);
        SetRankDisplayLabel(controller, "bigDisplaySwap", formatted);
    }

    internal void ApplyEndOfRunDivision(EndOfRunRankController controller, int division)
    {
        if (controller == null)
            return;

        var mode = Mode;
        var data = ReadEndOfRunRankData();
        var formatted = RankDisplayFormatter.FormatEndOfRunLabel(
            mode,
            data,
            currentText: null,
            fallbackPosition: null,
            fallbackDivision: division,
            isLegendary: false
        );
        SetRankDisplayLabel(controller, "bigDisplay", formatted);
        SetRankDisplayLabel(controller, "currentDisplay", formatted);
    }

    internal void ApplyEndOfRunRankUpCompleted(EndOfRunRankController controller)
    {
        if (controller == null)
            return;

        var traverse = Traverse.Create(controller);
        var postRunRank = traverse.Field("postRunRank").GetValue<ERank>();
        if (postRunRank == ERank.Legendary)
        {
            var position = traverse.Field("postRunLeaderboardPosition").GetValue<int>();
            ApplyEndOfRunLeaderboardPosition(controller, position);
        }
        else
        {
            var division = traverse.Field("postRunRankDivision").GetValue<int>();
            ApplyEndOfRunDivision(controller, division);
        }
    }

    internal static RankDisplayData? ReadMainMenuRankData()
    {
        var hero = ResolveMainMenuHero(out var isRandom);
        var heroId = BppClientCacheBridge.HeroIdFromClientHero(hero);
        return BppClientCacheBridge.TryGetRankDisplayData(heroId, isRandom, out var data)
            ? data
            : null;
    }

    private static RankDisplayData? ReadEndOfRunRankData()
    {
        var hero = Data.Run?.Player?.Hero ?? Data.SelectedHero;
        var heroId = BppClientCacheBridge.HeroIdFromClientHero(hero);
        return BppClientCacheBridge.TryGetRankDisplayData(heroId, isRandomHero: false, out var data)
            ? data
            : null;
    }

    internal static EHero ResolveMainMenuHero(out bool isRandomHero)
    {
        isRandomHero = !Data.HasActiveRun && PlayerPreferences.Data.RandomHeroEnabled;
        if (Data.HasActiveRun && Data.Run?.Player != null)
            return Data.Run.Player.Hero;
        return Data.SelectedHero;
    }

    private static void SetRankDisplayLabel(
        EndOfRunRankController controller,
        string fieldName,
        string text
    )
    {
        var display = Traverse.Create(controller).Field(fieldName).GetValue();
        if (display == null)
            return;

        var label = Traverse.Create(display).Field("rankLabel").GetValue<TMP_Text>();
        if (label == null)
            return;

        label.text = text;
    }
}
