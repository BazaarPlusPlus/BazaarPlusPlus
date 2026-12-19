using BazaarPlusPlus.Android.Game;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Game.BilingualItemNames;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using HarmonyLib;
using Il2CppTheBazaar.Tooltips;
using Il2CppTheBazaar.UI.Tooltips;

namespace BazaarPlusPlus.Android.Patches;

[HarmonyPatch(typeof(CardTooltipTypeHandler), nameof(CardTooltipTypeHandler.RenderCardUI))]
internal static class BilingualItemNamePatch
{
    [HarmonyPostfix]
    private static void Postfix(CardTooltipController controller, CardTooltipData tooltipData)
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            if (
                AndroidPatchHost.Features?.BilingualItemNames.Value != true
                || !TryShow(controller, tooltipData)
            )
                AndroidBilingualItemNames.Hide(controller);
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
        }
    }

    private static bool TryShow(CardTooltipController controller, CardTooltipData? tooltipData)
    {
        var card = tooltipData?.CardInstance;
        if (
            card == null
            || !AndroidCardFacets.Type.TryToFacet(card.Type, out var cardType)
            || !BilingualNameCardEligibility.IsSupported(cardType)
        )
            return false;

        var title = tooltipData!.CardTemplate?.Localization?.Title;
        var chinese = !LanguageCodeMatcher.IsChinese(L.CurrentLanguageCode);
        var secondary = chinese ? AndroidChineseTranslationCatalog.TryResolve(title) : title?.Text;
        if (chinese && secondary != null)
            secondary = L.ResolveChinese(secondary);
        return AndroidBilingualItemNames.TryShow(controller, secondary, chinese);
    }

    internal static void ReportFailure(Exception exception) =>
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.BilingualItemNames,
                "bilingual_item_names.tooltip.degraded",
                storm: ["reason_code"]
            ),
            exception,
            ("reason_code", BilingualLogReasonCode.TooltipPatchException)
        );
}

// Hero level and PvP views reuse the controller without rendering a card.
[HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.ResetValues))]
internal static class BilingualItemNameResetPatch
{
    [HarmonyPrefix]
    private static void Prefix(CardTooltipController __instance)
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            AndroidBilingualItemNames.Hide(__instance);
        }
        catch (Exception exception)
        {
            BilingualItemNamePatch.ReportFailure(exception);
        }
    }
}
