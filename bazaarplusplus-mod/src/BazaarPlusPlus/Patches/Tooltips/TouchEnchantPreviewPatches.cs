#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Mobile.Previews;
using HarmonyLib;
using TheBazaar.Tooltips;
using TheBazaar.UI.Tooltips;

namespace BazaarPlusPlus.Patches.Tooltips;

/// <summary>
/// The Mobile UI's enchant preview in the native tooltip's main text on a mobile platform
/// (ADR-0024, ADR-0025), matching the Android host's <c>CardTooltipRenderPatch</c>.
/// </summary>
[HarmonyPatch(typeof(CardTooltipTypeHandler), nameof(CardTooltipTypeHandler.RenderCardContents))]
internal static class TouchEnchantPreviewPatches
{
    private static int _failures;

    private static TouchEnchantPreview<CardTooltipData>? Preview =>
        BppPatchHost.TryGetFeatures(out var features) ? features?.TouchEnchantPreview : null;

    [HarmonyPrepare]
    private static bool Prepare() => TouchPlatform.IsMobile;

    [HarmonyPrefix]
    private static void Prefix(CardTooltipData tooltipData) => Preview?.Prepare(tooltipData);

    [HarmonyPostfix]
    private static void Postfix(CardTooltipController controller, CardTooltipData tooltipData)
    {
        try
        {
            if (
                controller.IsLegendTrayOnlyMode
                || tooltipData?.CardInstance?.Type is null or ECardType.SocketEffect
            )
                return;
            var slots = controller.passiveEffectObjects;
            if (slots == null || slots.Length == 0)
                return;
            var passive = slots[slots.Length - 1];
            if (passive == null)
                return;
            var preview = Preview;
            var section = preview?.TakePending(passive.textObject);
            if (section == null)
                return;
            var text = passive.textObject?.text ?? string.Empty;
            controller.passiveEffectParentVisibilityControl?.SetVisible(true);
            controller.dividerParent?.SetActive(true);
            passive.SetVisible(true);
            passive.ShowQuestBorder(false);
            passive.SetText(string.IsNullOrEmpty(text) ? section : $"{text}\n{section}");
            preview?.Fit(passive.textObject);
        }
        catch (Exception exception)
        {
            if (++_failures <= 5)
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Touch,
                        "touch.enchant_preview.append_failed"
                    ),
                    exception
                );
        }
    }

    [HarmonyFinalizer]
    private static void Finalizer() => Preview?.Clear();
}
