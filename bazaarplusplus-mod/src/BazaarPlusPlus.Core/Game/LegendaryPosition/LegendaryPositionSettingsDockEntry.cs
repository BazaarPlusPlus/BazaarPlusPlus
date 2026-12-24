#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.LegendaryPosition;

public static class LegendaryPositionSettingsDockEntry
{
    private static readonly LegendaryPositionDisplayMode[] Ladder =
    [
        LegendaryPositionDisplayMode.Default,
        LegendaryPositionDisplayMode.DualEmblemBar,
        LegendaryPositionDisplayMode.PositionWithRating,
        LegendaryPositionDisplayMode.HeroPositionWithRating,
        LegendaryPositionDisplayMode.Blank,
        LegendaryPositionDisplayMode.Fixed999999,
    ];

    private static readonly LocalizedTextSet DefaultStatus = new("DEF", "默认", "預設");
    private static readonly LocalizedTextSet DualEmblemBarStatus = new("DUAL", "双徽章", "雙徽章");
    private static readonly LocalizedTextSet PositionWithRatingStatus = new(
        "P|R",
        "总榜双显",
        "總榜雙顯"
    );
    private static readonly LocalizedTextSet HeroPositionWithRatingStatus = new(
        "HERO",
        "英雄分",
        "英雄分"
    );
    private static readonly LocalizedTextSet BlankStatus = new("BLANK", "无人知晓", "無人知曉");
    private static readonly LocalizedTextSet FixedStatus = new("999999", "战力爆表", "戰力爆表");

    public static CyclingSettingsDockEntry<LegendaryPositionDisplayMode> Create(
        Action<LegendaryPositionDisplayMode>? onChanged = null
    ) =>
        new(
            BppSettingsDockOrder.LegendaryPosition,
            "LegendaryPositionDisplay",
            LegendaryPositionSettingsMenuLabel.Resolve,
            Ladder,
            config => config.LegendaryPositionDisplayModeConfig.Value,
            (config, mode) => config.LegendaryPositionDisplayModeConfig.Value = mode,
            mode => mode != LegendaryPositionDisplayMode.Default,
            ResolveStatus,
            onChanged: onChanged
        );

    public static CyclingSettingsDockEntry<LegendaryPositionDisplayMode> Create(Action refreshUi) =>
        Create(refreshUi == null ? null : _ => refreshUi());

    public static string ResolveStatus(LegendaryPositionDisplayMode mode, string languageCode)
    {
        var status = mode switch
        {
            LegendaryPositionDisplayMode.DualEmblemBar => DualEmblemBarStatus,
            LegendaryPositionDisplayMode.PositionWithRating => PositionWithRatingStatus,
            LegendaryPositionDisplayMode.HeroPositionWithRating => HeroPositionWithRatingStatus,
            LegendaryPositionDisplayMode.Blank => BlankStatus,
            LegendaryPositionDisplayMode.Fixed999999 => FixedStatus,
            _ => DefaultStatus,
        };
        return status.Resolve(languageCode, L.CurrentMode);
    }
}
