using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using HarmonyLib;
using Il2CppBazaarGameClient.Domain.Tooltips;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppTheBazaar.Tooltips;
using Il2CppTheBazaar.UI.Tooltips;

namespace BazaarPlusPlus.Android.Patches;

[HarmonyPatch(typeof(Il2Cpp.CardController), nameof(Il2Cpp.CardController.ShowTooltips))]
internal static class CardTooltipPatch
{
    private const long LoggedHits = 5;

    [HarmonyPrefix]
    private static void Prefix(Il2Cpp.CardController __instance)
    {
        var hits = AndroidPatchHost.CountTooltip();
        if (hits <= LoggedHits)
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.tooltip.hit"),
                ("hits", hits)
            );
    }
}

[HarmonyPatch(
    typeof(TooltipParentComponent),
    nameof(TooltipParentComponent.HideCardTooltipController)
)]
internal static class CardTooltipHidePatch
{
    // Mobile input dismisses the native tooltip after the BPP button's onClick, even for touches
    // inside its own drawer.
    //
    // It also dismisses it while a press is down on a column the dock has mirrored: the game answers
    // "is this press on the panel" from the edge it placed the column on, and a mirrored column is no
    // longer there. That reads as a tap outside, tears the panel down under the finger, and leaves
    // nothing to scroll -- which is the "it will not scroll once it has moved" case.
    [HarmonyPrefix]
    private static bool Prefix() =>
        Il2CppTheBazaar.Data.IsInCombat
        || (
            AndroidPatchHost.Features?.PreviewSwitches?.ContainsPointer() != true
            && !TooltipPositionPatch.PressOnMirroredColumn()
        );

    [HarmonyPostfix]
    private static void Postfix(TooltipParentComponent __instance, bool __runOriginal)
    {
        if (!__runOriginal)
            return;
        AndroidPatchHost.CountTooltipHidden();
        try
        {
            AndroidUpgradePreview.OnTooltipHidden(__instance);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("upgrade_preview", exception);
        }
    }
}

[HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.Lock))]
internal static class CardTooltipLockPatch
{
    private struct LockState
    {
        public UnityEngine.Vector3? Offset;
        public float Height;
    }

    [HarmonyPrefix]
    private static void Prefix(CardTooltipController __instance, out LockState __state)
    {
        TooltipPositionPatch.BeginLock(__instance, out __state.Offset);
        __state.Height = TooltipPositionPatch.BeginPortraitZoom(__instance);
    }

    [HarmonyFinalizer]
    private static void Finalizer(CardTooltipController __instance, LockState __state)
    {
        if (__instance == null)
            return;
        if (__state.Offset is { } offset)
            __instance.mobileLockWorldOffset = offset;
        if (__state.Height > 0f)
            __instance.mobileLockedScreenHeight = __state.Height;
        if (!__instance.isLocked)
            TooltipPositionPatch.EndLock(__instance);
    }
}

[HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.Unlock))]
internal static class CardTooltipUnlockPatch
{
    [HarmonyPostfix]
    private static void Postfix(CardTooltipController __instance) =>
        TooltipPositionPatch.EndLock(__instance);
}

[HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.ShowTooltipController))]
internal static class CardTooltipShowPatch
{
    [HarmonyPrefix]
    private static void Prefix(
        CardTooltipController __instance,
        UnityEngine.Transform __0,
        Il2CppTheBazaar.Tooltips.ITooltipData __2,
        bool __3,
        CardTooltipController? __4
    )
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        var current = __instance.CurrentTooltipData;
        if ((current?.Pointer ?? IntPtr.Zero) == (__2?.Pointer ?? IntPtr.Zero))
            return;
        TooltipPositionPatch.BeginShow(__instance, __0, __3, __4);
    }
}

[HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.StartTooltipFadeOut))]
internal static class CardTooltipBeginFadePatch
{
    [HarmonyPrefix]
    private static void Prefix(CardTooltipController __instance)
    {
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        if (
            !__instance._isInitialized
            || !__instance.gameObject.activeInHierarchy
            || (
                Il2CppTheBazaar.Data.TooltipParentComponent
                    is { IsCardToCardTransitionActive: true }
                && __instance.GetDisplayMode()
                    != BaseTooltipController.DisplayMode.SecondaryUpgradeTooltip
            )
        )
            return;
        TooltipPositionPatch.BeginClose(__instance);
    }
}

[HarmonyPatch(typeof(CardTooltipController), nameof(CardTooltipController.OnFadeOutComplete))]
internal static class CardTooltipFadeOutPatch
{
    [HarmonyPostfix]
    private static void Postfix(CardTooltipController __instance) =>
        TooltipPositionPatch.EndClose(__instance);
}

[HarmonyPatch(typeof(CardTooltipTypeHandler), nameof(CardTooltipTypeHandler.RenderCardContents))]
internal static class CardTooltipRenderPatch
{
    [HarmonyPrefix]
    private static void Prefix(CardTooltipController controller, CardTooltipData tooltipData)
    {
        AndroidPatchHost.CountTooltipRender();
        if (AndroidPatchHost.Mode != AndroidPatchMode.Enabled)
            return;
        try
        {
            if (!controller.IsPositioningSecondaryTooltip)
            {
                var cardController = Il2CppTheBazaar.Data.CardAndSkillLookup?.GetCardController(
                    tooltipData.CardInstance
                );
                AndroidUpgradePreview.OnShowTooltips(cardController);
                AndroidPatchHost.Features?.TooltipPreviewHost?.Observe(controller, tooltipData);
            }
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("preview_switches", exception);
        }
        try
        {
            AndroidPatchHost.Features?.RunSkillImpactTooltip?.Prepare(controller, tooltipData);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("run_skill_impact", exception);
        }
        AndroidPatchHost.Features?.EnchantPreview?.Prepare(tooltipData);
        AndroidUpgradePreviewValues.Prepare(tooltipData);
    }

    // Native RenderPassiveEffects can receive garbage in x0 (#1431). Read the completed
    // slots here, before the finalizer clears pending previews and HandleTooltip positions them.
    [HarmonyPostfix]
    private static void Postfix(CardTooltipController controller, CardTooltipData tooltipData)
    {
        try
        {
            if (!HasPassiveSlots(controller.IsLegendTrayOnlyMode, tooltipData?.CardInstance?.Type))
                return;
            var slots = controller.passiveEffectObjects;
            if (slots == null || slots.Length == 0)
                return;
            // Keep the fitted label stable across pooled cards with different effect counts.
            var passive = slots[slots.Length - 1];
            if (passive == null)
                return;
            for (var index = slots.Length - 1; index >= 0; index--)
            {
                var slot = slots[index];
                if (slot == null || string.IsNullOrEmpty(slot.textObject?.text))
                    continue;
                AppendPreviews(controller, slot);
                break;
            }
            var text = passive.textObject?.text ?? string.Empty;
            var section = AndroidPatchHost.Features?.EnchantPreview?.TakePending(
                passive.textObject
            );
            // TakePending restores the item's height. Restore the skill's height before
            // fitting a new item on the same native label.
            try
            {
                var features = AndroidPatchHost.Features;
                features?.RunSkillImpactTooltip?.ApplyToPassive(
                    controller,
                    passive,
                    text,
                    EncounterPreviewPatch.PreviewTextPercent(features)
                );
            }
            catch (Exception exception)
            {
                AndroidPatchHost.ReportProbeError("run_skill_impact", exception);
            }
            if (section == null)
                return;
            ShowPassive(controller, passive);
            passive.SetText(string.IsNullOrEmpty(text) ? section : $"{text}\n{section}");
            AndroidPatchHost.Features?.EnchantPreview?.Fit(passive.textObject);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("enchant_preview", exception);
        }
    }

    [HarmonyFinalizer]
    private static void Finalizer()
    {
        AndroidPatchHost.Features?.RunSkillImpactTooltip?.Clear();
        AndroidPatchHost.Features?.EnchantPreview?.Clear();
        AndroidUpgradePreviewValues.Return();
    }

    // The socket-effect path only draws a legend. Its pooled passive labels can be stale.
    internal static bool HasPassiveSlots(bool legendOnly, ECardType? type) =>
        !legendOnly && type is not (null or ECardType.SocketEffect);

    private static void AppendPreviews(
        CardTooltipController controller,
        CardEffectTooltipController slot
    )
    {
        var original = slot.textObject?.text;
        if (string.IsNullOrEmpty(original))
            return;
        var text = original;
        PackageMerchantSummaryPatch.Append(controller, ref text);
        EncounterPreviewPatch.Append(controller, ref text);
        if (text != original)
            slot.SetText(text);
    }

    internal static void ShowPassive(
        CardTooltipController controller,
        CardEffectTooltipController slot
    )
    {
        controller.passiveEffectParentVisibilityControl?.SetVisible(true);
        controller.dividerParent?.SetActive(true);
        slot.SetVisible(true);
        slot.ShowQuestBorder(false);
    }
}

[HarmonyPatch(typeof(CardTooltipData), nameof(CardTooltipData.RenderTooltip))]
internal static class UpgradeValueTextPatch
{
    [HarmonyPrefix]
    private static bool Prefix(
        CardTooltipData __instance,
        TooltipBuilder builder,
        ref string __result
    )
    {
        try
        {
            if (!AndroidUpgradePreviewValues.TryRender(__instance, builder, out var rendered))
                return true;
            __result = rendered;
            return false;
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("upgrade_values", exception);
            return true;
        }
    }
}

[HarmonyPatch(typeof(CooldownRenderer), nameof(CooldownRenderer.RenderFromTooltip))]
internal static class UpgradeValueCooldownPatch
{
    [HarmonyPostfix]
    private static void Postfix(CooldownRenderer __instance, CardTooltipData tooltipData)
    {
        try
        {
            AndroidUpgradePreviewValues.OnCooldownRendered(__instance, tooltipData);
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("upgrade_values", exception);
        }
    }
}
