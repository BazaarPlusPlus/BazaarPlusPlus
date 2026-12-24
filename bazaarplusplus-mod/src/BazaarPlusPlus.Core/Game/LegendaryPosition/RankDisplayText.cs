#nullable enable
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.LegendaryPosition;

public static class RankDisplayText
{
    private static readonly LocalizedTextSet OverallHeader = new("OVERALL", "总榜", "總榜");

    private static readonly LocalizedTextSet HeroRatingsHeader = new(
        "HERO RATINGS",
        "英雄分",
        "英雄分"
    );

    public static string Overall() => OverallHeader.Resolve(L.CurrentLanguageCode, L.CurrentMode);

    public static string HeroRatings() =>
        HeroRatingsHeader.Resolve(L.CurrentLanguageCode, L.CurrentMode);
}
