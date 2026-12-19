#nullable enable
using BazaarPlusPlus.Game.Tooltips;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using HarmonyLib;
using TheBazaar;
using TheBazaar.UI.Tooltips;

namespace BazaarPlusPlus.Patches.Tooltips;

[HarmonyPatch(
    typeof(CardTooltipController),
    nameof(CardTooltipController.RenderPassiveEffectTextBlock)
)]
internal static class RunSkillImpactTooltipPatch
{
    internal const string SectionKey = "run-skill-impact";
    private static readonly BppTooltipSections.Style SectionStyle = new()
    {
        ShowNativeDivider = true,
        DividerHorizontalInset = 12f,
        FontScale = 0.75f,
        SectionTopPaddingScale = 0.75f,
        SectionBottomPaddingScale = 1.0f,
    };

    [HarmonyPostfix]
    private static void Postfix(
        CardTooltipController __instance,
        object? __0,
        List<CardQuestGroupData>? questData
    )
    {
        try
        {
            BppTooltipSections.Hide(__instance, SectionKey);
            if (questData == null)
                return;
            var content = BppPatchHost.Features.RunSkillImpact.TryResolveTooltipText(__instance);
            if (!string.IsNullOrEmpty(content))
                BppTooltipSections.TryShow(
                    __instance,
                    SectionKey,
                    __instance.passiveEffectParent,
                    content!,
                    SectionStyle
                );
        }
        catch (Exception ex)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Tooltips,
                    "tooltips.run_skill_impact.degraded",
                    storm: ["reason_code"]
                ),
                ex,
                ("reason_code", TooltipLogReasonCode.RenderException)
            );
        }
    }

    internal static void ClearPooledPresentation() => BppTooltipSections.HideAll(SectionKey);
}

[HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.ResetValues))]
internal static class RunSkillImpactTooltipResetPatch
{
    [HarmonyFinalizer]
    private static void Finalizer(CardTooltipController __instance) =>
        BppTooltipSections.Hide(__instance, RunSkillImpactTooltipPatch.SectionKey);
}

[HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.ClearCurrentCard))]
internal static class RunSkillImpactTooltipClearPatch
{
    [HarmonyPrefix]
    private static void Prefix(CardTooltipController __instance) =>
        BppTooltipSections.Hide(__instance, RunSkillImpactTooltipPatch.SectionKey);
}

[HarmonyPatch(typeof(CardTooltipController), "OnDisable")]
internal static class RunSkillImpactTooltipDisablePatch
{
    [HarmonyPrefix]
    private static void Prefix(CardTooltipController __instance) =>
        BppTooltipSections.Hide(__instance, RunSkillImpactTooltipPatch.SectionKey);
}
