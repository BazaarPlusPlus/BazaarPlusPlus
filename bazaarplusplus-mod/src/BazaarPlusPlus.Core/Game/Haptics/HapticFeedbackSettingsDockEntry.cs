#nullable enable
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.Haptics;

public static class HapticFeedbackSettingsDockEntry
{
    public static readonly LocalizedTextSet Labels = new("Haptic Feedback", "触觉震动", "觸覺震動");

    public static CyclingSettingsDockEntry<bool> Create(
        Action<bool>? onChanged = null,
        Func<bool>? isAvailable = null
    ) =>
        CyclingSettingsDockEntry<bool>.Toggle(
            BppSettingsDockOrder.HapticFeedback,
            "HapticFeedback",
            language => Labels.Resolve(language, L.CurrentMode),
            config => config.EnableHapticFeedbackConfig?.Value == true,
            (config, enabled) =>
            {
                if (config.EnableHapticFeedbackConfig is { } setting)
                    setting.Value = enabled;
            },
            onChanged,
            isVisible: isAvailable == null ? null : _ => isAvailable()
        );
}
