#nullable enable
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.LegendaryPosition;

public static class RankDisplayText
{
    private static readonly LocalizedTextSet OverallHeader = new("OVERALL", "总榜", "總榜");

    public static string Overall() => OverallHeader.Resolve(L.CurrentLanguageCode, L.CurrentMode);
}
