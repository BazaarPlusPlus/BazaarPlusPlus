#nullable enable
using BazaarPlusPlus.Game.Settings;

namespace BazaarPlusPlus.Game.NameOverride;

public static class NameOverrideSettingsDockEntry
{
    public static CyclingSettingsDockEntry<bool> Create(Action<bool>? onChanged = null) =>
        CyclingSettingsDockEntry<bool>.Toggle(
            BppSettingsDockOrder.NameOverride,
            "NameOverride",
            NameOverrideSettingsMenuLabel.Resolve,
            config => config.EnableNameOverrideConfig.Value,
            (config, enabled) => config.EnableNameOverrideConfig.Value = enabled,
            onChanged
        );
}
