#nullable enable
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.LegendaryPosition;

public static class LegendaryPositionSettingsMenuLabel
{
    private static readonly LocalizedTextSet Labels = new("Rank Display", "排位显示", "排位顯示");

    public static string Resolve(string languageCode) =>
        Labels.Resolve(languageCode, L.CurrentMode);
}
