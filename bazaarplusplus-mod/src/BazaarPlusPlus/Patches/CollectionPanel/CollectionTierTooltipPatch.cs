#nullable enable
using System.Text;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Game.CollectionPanel;
using BazaarPlusPlus.Game.CollectionPanel.Tooltips;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using HarmonyLib;
using TheBazaar;
using TheBazaar.AppFramework;
using TheBazaar.Localization;
using TheBazaar.Tooltips;
using TheBazaar.UI.Tooltips;
using TheBazaar.Utilities;

namespace BazaarPlusPlus.Patches.CollectionPanel;

[HarmonyPatch(typeof(CardTooltipData), nameof(CardTooltipData.GetActiveAbilityTooltipBlock))]
internal static class CollectionTierActiveTooltipPatch
{
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(CardTooltipData __instance, ref List<TooltipSegment> __result)
    {
        if (CollectionTierTooltipPreview.IsRenderingVariant)
            return;

        try
        {
            CollectionTierTooltipPreview.MergeActive(__instance, __result);
        }
        catch (Exception ex)
        {
            CollectionTierTooltipLog.ReportDegraded(CollectionTierField.Active, ex);
        }
    }
}

[HarmonyPatch(typeof(CardTooltipData), nameof(CardTooltipData.GetPassiveTooltipBlock))]
internal static class CollectionTierPassiveTooltipPatch
{
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(CardTooltipData __instance, object? __result)
    {
        if (CollectionTierTooltipPreview.IsRenderingVariant)
            return;

        try
        {
            if (__result is List<TooltipSegment> segments)
                CollectionTierTooltipPreview.MergePassiveSegments(__instance, segments);
            else if (__result is ValueTuple<StringBuilder, TooltipSegment?> legacyResult)
                CollectionTierTooltipPreview.MergePassiveLegacy(__instance, legacyResult);
        }
        catch (Exception ex)
        {
            CollectionTierTooltipLog.ReportDegraded(CollectionTierField.Passive, ex);
        }
    }
}

[HarmonyPatch(typeof(CooldownRenderer), nameof(CooldownRenderer.RenderFromTooltip))]
internal static class CollectionTierCooldownTooltipPatch
{
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(CooldownRenderer __instance, CardTooltipData tooltipData)
    {
        try
        {
            if (
                !CollectionTierTooltipPreview.TryGetTierAttributeValues(
                    tooltipData,
                    ECardAttributeType.CooldownMax,
                    "0.#",
                    out var values
                )
            )
                return;

            if (values.Count == 2)
            {
                __instance.SetCooldown(values[0].Text, canFuse: true, values[1].Text);
                return;
            }

            __instance.SetCooldown(CollectionTierTooltipTextMerger.MergeCooldown(values));
        }
        catch (Exception ex)
        {
            CollectionTierTooltipLog.ReportDegraded(CollectionTierField.Cooldown, ex);
        }
    }
}

[HarmonyPatch(typeof(AmmoRenderer), nameof(AmmoRenderer.RenderFromTooltip))]
internal static class CollectionTierAmmoTooltipPatch
{
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(AmmoRenderer __instance, CardTooltipData tooltipData)
    {
        try
        {
            if (
                !CollectionTierTooltipPreview.TryGetTierAttributeValues(
                    tooltipData,
                    ECardAttributeType.AmmoMax,
                    "0",
                    out var values
                )
            )
                return;

            if (values.Count == 2)
            {
                __instance.SetAmmo(values[0].Text, canFuse: true, values[1].Text);
                return;
            }

            __instance.SetAmmo(CollectionTierTooltipTextMerger.MergeAmmo(values));
        }
        catch (Exception ex)
        {
            CollectionTierTooltipLog.ReportDegraded(CollectionTierField.Ammo, ex);
        }
    }
}

[HarmonyPatch(typeof(CritRenderer), nameof(CritRenderer.RenderFromTooltip))]
internal static class CollectionTierCritTooltipPatch
{
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(CritRenderer __instance, CardTooltipData tooltipData)
    {
        try
        {
            if (CollectionTierTooltipPreview.MergedCrit(tooltipData) is { } text)
                __instance.SetCritText(text);
        }
        catch (Exception ex)
        {
            CollectionTierTooltipLog.ReportDegraded(CollectionTierField.Crit, ex);
        }
    }
}

[HarmonyPatch(typeof(SellPriceRenderer), nameof(SellPriceRenderer.Render))]
internal static class CollectionTierSellPriceTooltipPatch
{
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(
        CardTooltipController ____controller,
        TextMeshProUGUI ____text,
        LocalizableText ____defaultText
    )
    {
        try
        {
            if (
                ____controller == null
                || ____text == null
                || ____controller.CurrentCard is not { Owner: null, Type: ECardType.Item }
                || ____controller.CurrentTooltipData is not CardTooltipData data
                || !CollectionTierTooltipPreview.TryGetTierAttributeValues(
                    data,
                    ECardAttributeType.SellPrice,
                    "0",
                    out var values
                )
            )
                return;

            var price = Data
                .TooltipTypography.GetAttributeStringWithIcon(
                    ECardAttributeType.SellPrice,
                    CollectionTierTooltipTextMerger.Merge(values)
                )
                .tooltipSegment;
            var format = Services
                .Get<LocalizationService>()
                .TryGetText(____defaultText, out var translation)
                ? translation
                : ____defaultText.Text;
            ____text.text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                format,
                price
            );
        }
        catch (Exception ex)
        {
            CollectionTierTooltipLog.ReportDegraded(CollectionTierField.SellPrice, ex);
        }
    }
}

internal static class CollectionTierTooltipLog
{
    internal static void ReportDegraded(CollectionTierField tierField, Exception exception) =>
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.CollectionPanel,
                "collection_panel.tier_tooltip.degraded",
                storm: ["tier_field", "reason_code"]
            ),
            exception,
            ("tier_field", tierField),
            ("reason_code", CollectionPanelLogReasonCode.TierTooltipMergeException)
        );
}
