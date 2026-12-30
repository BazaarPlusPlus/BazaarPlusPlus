#nullable enable

using BazaarPlusPlus.Game.Tooltips;
using BazaarPlusPlus.GameInterop.MonsterBoardPreview;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using HarmonyLib;
using TheBazaar;
using TheBazaar.UI.Tooltips;

namespace BazaarPlusPlus.Patches.Tooltips;

[HarmonyPatch]
internal static class MonsterItemLookupPatch
{
    internal const string SectionKey = "monster-item-lookup";

    private static readonly LocalizedTextSet Hint = new(
        "Right-click to try in Ten-Win Builds",
        "右键联动十胜阵容",
        "右鍵聯動十勝陣容"
    );

    private static readonly BppTooltipSections.Style SectionStyle = new()
    {
        ShowNativeDivider = true,
        DividerHorizontalInset = 12f,
        FontScale = 0.75f,
        SectionTopPaddingScale = 0.75f,
        SectionBottomPaddingScale = 1.0f,
    };

    [HarmonyPrepare]
    private static bool Prepare() => !TouchPlatform.IsMobile;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(CardTooltipTypeHandler), "RenderCardUI")]
    private static void Render(CardTooltipController controller)
    {
        try
        {
            BppTooltipSections.Hide(controller, SectionKey);
            if (
                !Data.IsInCombat
                && CanOpenLiveBuildPanel()
                && NativeMonsterItemHover.Resolve(controller) != null
            )
            {
                BppTooltipSections.TryShow(
                    controller,
                    SectionKey,
                    controller.passiveEffectParent,
                    L.Resolve(Hint),
                    SectionStyle
                );
            }
        }
        catch (Exception ex)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Tooltips,
                    "tooltips.section.degraded",
                    storm: ["section_id", "reason_code"]
                ),
                ex,
                ("section_id", TooltipSectionId.MonsterItemLookup),
                ("reason_code", TooltipLogReasonCode.RenderException)
            );
        }
    }

    // A finalizer clears the custom section even if native ResetValues throws.
    [HarmonyFinalizer]
    [HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.ResetValues))]
    private static void Reset(CardTooltipController __instance) =>
        BppTooltipSections.Hide(__instance, SectionKey);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.ClearCurrentCard))]
    private static void Clear(CardTooltipController __instance) =>
        BppTooltipSections.Hide(__instance, SectionKey);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(CardTooltipController), "OnDisable")]
    private static void Disable(CardTooltipController __instance) =>
        BppTooltipSections.Hide(__instance, SectionKey);

    // Both controllers receive LockTooltip on release, before the overlay host's Update.
    [HarmonyPrefix]
    [HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.LockTooltipToggle))]
    private static bool AllowNativeToggle(CardTooltipController __instance)
    {
        return AllowToggle(
            Data.IsInCombat,
            CanOpenLiveBuildPanel,
            () => NativeMonsterItemHover.ShouldSuppressNativeToggle(__instance)
        );
    }

    internal static bool AllowToggle(bool combat, Func<bool> canOpen, Func<bool> suppress) =>
        combat || !canOpen() || !suppress();

    private static bool CanOpenLiveBuildPanel() =>
        BppPatchHost.TryGetFeatures(out var features)
        && features?.CanOpenLiveBuildPanelFromMonsterItem?.Invoke() == true;
}
