#nullable enable
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.SkillAnimations;

public static class AnimatedSkillsSettingsDockEntry
{
    private static readonly LocalizedTextSet Labels = new(
        "Animated Skills",
        "动态技能图标",
        "動態技能圖示"
    );

    public static CyclingSettingsDockEntry<bool> Create() =>
        CyclingSettingsDockEntry<bool>.Toggle(
            BppSettingsDockOrder.AnimatedSkills,
            "AnimatedSkills",
            languageCode => Labels.Resolve(languageCode, L.CurrentMode),
            config => config.EnableAnimatedSkillsConfig!.Value,
            (config, enabled) => config.EnableAnimatedSkillsConfig!.Value = enabled
        );
}
