#nullable enable
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.BilingualItemNames;

public static class BilingualItemNamesSettingsDockEntry
{
    private static readonly LocalizedTextSet Labels = new(
        "Bilingual Names",
        "双语名称",
        "雙語名稱",
        "Zweisprachige Namen",
        "Nomes Bilíngues",
        "이중 언어 이름",
        "Nomi Bilingue"
    );

    public static CyclingSettingsDockEntry<bool> Create(Action<bool>? onChanged = null) =>
        CyclingSettingsDockEntry<bool>.Toggle(
            BppSettingsDockOrder.BilingualItemNames,
            "BilingualItemNames",
            languageCode => Labels.Resolve(languageCode, L.CurrentMode),
            config => config.EnableBilingualItemNamesConfig.Value,
            (config, enabled) => config.EnableBilingualItemNamesConfig.Value = enabled,
            onChanged
        );
}
