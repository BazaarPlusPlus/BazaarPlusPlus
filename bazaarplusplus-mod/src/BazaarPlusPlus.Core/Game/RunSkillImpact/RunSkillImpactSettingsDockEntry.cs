#nullable enable
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public static class RunSkillImpactSettingsDockEntry
{
    private static readonly LocalizedTextSet Labels = new(
        "Run Skill Impact",
        "技能本局收益",
        "技能本局收益"
    );

    public static CyclingSettingsDockEntry<bool> Create(Action<bool>? onChanged = null) =>
        CyclingSettingsDockEntry<bool>.Toggle(
            BppSettingsDockOrder.RunSkillImpact,
            "RunSkillImpact",
            language => Labels.Resolve(language, L.CurrentMode),
            config => config.EnableRunSkillImpactConfig.Value,
            (config, enabled) => config.EnableRunSkillImpactConfig.Value = enabled,
            onChanged
        );
}
