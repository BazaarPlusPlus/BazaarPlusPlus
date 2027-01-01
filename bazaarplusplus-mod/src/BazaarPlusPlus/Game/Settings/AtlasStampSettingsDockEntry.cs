#nullable enable
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.Settings;

internal static class AtlasStampSettingsDockEntry
{
    private static readonly LocalizedTextSet Label = new(
        "Atlas Stamp Tracking",
        "地图集印章追踪",
        "地圖集印章追蹤"
    );

    internal static CyclingSettingsDockEntry<bool> CreateEntry() =>
        CyclingSettingsDockEntry<bool>.Toggle(
            BppSettingsDockOrder.AtlasStamps,
            "AtlasStamps",
            language => Label.Resolve(language, L.CurrentMode),
            config => config.EnableAtlasStampsConfig!.Value,
            (config, value) => config.EnableAtlasStampsConfig!.Value = value
        );
}
