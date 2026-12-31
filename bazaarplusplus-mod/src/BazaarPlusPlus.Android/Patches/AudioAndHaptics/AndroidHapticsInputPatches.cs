#nullable enable
using BazaarPlusPlus.Game.Haptics;
using HarmonyLib;
using Il2Cpp;
using Il2CppBazaarGameClient.Domain.Models.Cards;
using Il2CppTheBazaar;
using Il2CppTheBazaar.Game.Cards;
using Il2CppTheBazaar.Game.Cards.Animation;
using UnityEngine.Playables;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.Patches;

[HarmonyPatch(typeof(Button), "Press")]
internal static class AndroidHapticsButtonPatch
{
    private static void Prefix(Button? __instance, out long __state)
    {
        try
        {
            __state =
                __instance is { WasCollected: false }
                && __instance != null
                && __instance.IsActive()
                && __instance.IsInteractable()
                    ? AndroidPatchHost.CurrentHapticDomainSequence()
                    : -1L;
        }
        catch (Exception)
        {
            __state = -1L;
        }
    }

    private static void Postfix(long __state)
    {
        if (__state >= 0L && AndroidPatchHost.CurrentHapticDomainSequence() == __state)
            AndroidPatchHost.NotifyHapticUiButtonClicked();
    }
}

[HarmonyPatch(typeof(Toggle), "InternalToggle")]
internal static class AndroidHapticsTogglePatch
{
    private static void Prefix(Toggle? __instance, out long __state)
    {
        try
        {
            __state =
                __instance is { WasCollected: false }
                && __instance != null
                && __instance.IsActive()
                && __instance.IsInteractable()
                    ? AndroidPatchHost.CurrentHapticDomainSequence()
                    : -1L;
        }
        catch (Exception)
        {
            __state = -1L;
        }
    }

    private static void Postfix(long __state)
    {
        if (__state >= 0L && AndroidPatchHost.CurrentHapticDomainSequence() == __state)
            AndroidPatchHost.NotifyHapticUiButtonClicked();
    }
}

[HarmonyPatch(typeof(CardController), "Select", new Type[0])]
internal static class AndroidHapticsCardFocusPatch
{
    private static void Prefix(CardController? __instance, out bool __state)
    {
        try
        {
            __state =
                __instance is { WasCollected: false }
                && __instance != null
                && __instance.IsCursorOverCard;
        }
        catch (Exception)
        {
            __state = true;
        }
    }

    private static void Postfix(CardController? __instance, bool __state)
    {
        try
        {
            if (
                !__state
                && __instance is { WasCollected: false }
                && __instance != null
                && __instance.IsCardVisible
                && __instance.IsCursorOverCard
            )
                AndroidPatchHost.NotifyHapticCardFocused();
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(QuickConfirmDragPresenter), "SetState")]
internal static class AndroidHapticsQuickConfirmPatch
{
    private static void Prefix(QuickConfirmDragPresenter? __instance, out bool __state)
    {
        try
        {
            __state =
                __instance is { WasCollected: false } && __instance != null && __instance.IsArmed;
        }
        catch (Exception)
        {
            __state = false;
        }
    }

    private static void Postfix(QuickConfirmDragPresenter? __instance, bool __state)
    {
        try
        {
            var armed =
                __instance is { WasCollected: false } && __instance != null && __instance.IsArmed;
            if (!__state && armed)
                AndroidPatchHost.NotifyHapticQuickConfirmArmed();
            else if (__state && !armed)
                AndroidPatchHost.NotifyHapticQuickConfirmEnded();
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(CardVFXController), nameof(CardVFXController.PlayCardVFX))]
internal static class AndroidHapticsCardLandPatch
{
    internal static bool IsPlayerOwned(Card card)
    {
        var owner = card.Owner;
        var player = Data.Run?.Player;
        return owner is { WasCollected: false }
            && player is { WasCollected: false }
            && owner.Pointer == player.Pointer;
    }

    private static void Prefix(CardVFXController? __instance, string? vfxName)
    {
        try
        {
            if (__instance is not { WasCollected: false } || __instance == null)
                return;
            if (string.IsNullOrEmpty(vfxName))
                return;

            if (string.Equals(vfxName, "Impact", StringComparison.Ordinal))
            {
                var controller = __instance.GetComponent<CardController>();
                if (controller is not { WasCollected: false } || controller == null)
                    return;
                var card = controller.CardData;
                if (card is not { WasCollected: false })
                    return;

                if (controller.CardAction() == CardController.CardActions.ToFuse)
                    AndroidPatchHost.NotifyHapticHeavyBoardSlam((int)card.Size);
                else
                    AndroidPatchHost.NotifyHapticCardLanded(
                        (int)card.Size,
                        (int)card.Tier,
                        card.InstanceId?.Value
                    );
                return;
            }

            if (string.Equals(vfxName, "Fusion", StringComparison.Ordinal))
            {
                AndroidPatchHost.NotifyHapticFusionBurst();
                return;
            }

            if (
                string.Equals(vfxName, "CardToStashFlash", StringComparison.Ordinal)
                || string.Equals(vfxName, "ToStashFlash", StringComparison.Ordinal)
            )
            {
                AndroidPatchHost.NotifyHapticCardStashFlash();
                return;
            }

            if (string.Equals(vfxName, "EnchantDustFall", StringComparison.Ordinal))
            {
                var controller = __instance.GetComponent<CardController>();
                var card =
                    controller is { WasCollected: false } && controller != null
                        ? controller.CardData
                        : null;
                var size = card is { WasCollected: false } ? (int)card.Size : 2;
                AndroidPatchHost.NotifyHapticHeavyBoardSlam(size);
            }
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(CardVFXController), nameof(CardVFXController.PlayCardUpgradeVFX))]
internal static class AndroidHapticsCardUpgradeVfxPatch
{
    private static void Postfix() => AndroidPatchHost.NotifyHapticCardUpgraded();
}

[HarmonyPatch(typeof(ItemController), nameof(ItemController.OnEnchanted))]
internal static class AndroidHapticsCardEnchantedPatch
{
    private static void Prefix(ItemController? __instance)
    {
        try
        {
            if (
                __instance is { WasCollected: false }
                && __instance != null
                && __instance.CardAction() == CardController.CardActions.ToEnchant
            )
                AndroidPatchHost.NotifyHapticCardEnchanted();
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(
    typeof(EncounterCardClickPresentation),
    nameof(EncounterCardClickPresentation.PlayClickPresentation)
)]
internal static class AndroidHapticsEncounterClickPatch
{
    private static void Postfix(EncounterCardClickPresentation? __instance)
    {
        try
        {
            if (__instance is not { WasCollected: false } || __instance == null)
                return;

            var directors = __instance.GetComponentsInChildren<PlayableDirector>(true);
            if (directors is not { WasCollected: false })
                return;

            PlayableDirector? playing = null;
            for (var i = 0; i < directors.Count; i++)
            {
                var candidate = directors[i];
                if (
                    candidate is { WasCollected: false }
                    && candidate != null
                    && candidate.state == PlayState.Playing
                )
                {
                    playing = candidate;
                    break;
                }
            }
            if (playing == null)
                return;

            var asset = playing.playableAsset;
            var assetName = asset is { WasCollected: false } && asset != null ? asset.name : null;
            if (string.IsNullOrEmpty(assetName))
                return;

            long slamDelayMs;
            if (assetName.IndexOf("SplineTrack", StringComparison.OrdinalIgnoreCase) >= 0)
                slamDelayMs = MobileHapticController.DefaultEncounterClickSlamMs;
            else if (assetName.IndexOf("MagicMirror", StringComparison.OrdinalIgnoreCase) >= 0)
                slamDelayMs = MobileHapticController.DefaultMagicMirrorClickSlamMs;
            else
                return;

            var trackedDirector = playing;
            AndroidPatchHost.NotifyHapticEncounterClickSlam(
                slamDelayMs,
                () =>
                    trackedDirector is { WasCollected: false }
                    && trackedDirector != null
                    && trackedDirector.isActiveAndEnabled
                    && trackedDirector.state == PlayState.Playing
            );
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(SkillPurchaseAnimationDriver), nameof(SkillPurchaseAnimationDriver.Play))]
internal static class AndroidHapticsSkillPurchasePatch
{
    private static void Postfix(CardController? itemController)
    {
        try
        {
            if (itemController is not { WasCollected: false } || itemController == null)
                return;
            var card = itemController.CardData;
            if (
                card is not { WasCollected: false }
                || !AndroidHapticsCardLandPatch.IsPlayerOwned(card)
            )
                return;

            var tracked = itemController;
            var isFusion = tracked.CardAction() == CardController.CardActions.ToFuse;
            AndroidPatchHost.NotifyHapticSkillPurchaseFly(
                (int)card.Tier,
                () =>
                    tracked is { WasCollected: false }
                    && tracked != null
                    && tracked.isActiveAndEnabled,
                isFusion,
                card.TemplateId.ToString()
            );
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(SkillPresentationManager), nameof(SkillPresentationManager.PlayUpdateImpact))]
internal static class AndroidHapticsSkillUpdatePatch
{
    private static void Postfix(SkillPresentationManager? __instance)
    {
        try
        {
            if (
                __instance is not { WasCollected: false }
                || __instance == null
                || __instance.SelectedPresentationType
                    != SkillPresentationManager.PresentationType.Player
            )
                return;

            var board = BoardManager.Instance;
            var suppressedByBoardAnim =
                board is { WasCollected: false }
                && board != null
                && board.IsPlayingUpgradeOrFuseAnimation;
            var currentSkill = __instance._currentSkill;
            var card =
                currentSkill is { WasCollected: false } && currentSkill != null
                    ? currentSkill.Card
                    : null;
            var skillTemplateId = card is { WasCollected: false }
                ? card.TemplateId.ToString()
                : null;
            AndroidPatchHost.NotifyHapticSkillUpgraded(skillTemplateId, suppressedByBoardAnim);
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(
    typeof(CardPlayerCarpetAnimationDriver),
    nameof(CardPlayerCarpetAnimationDriver.Play)
)]
internal static class AndroidHapticsCardCarpetPurchasePatch
{
    private static void Postfix(ItemController? itemController)
    {
        try
        {
            if (itemController is not { WasCollected: false } || itemController == null)
                return;
            var card = itemController.CardData;
            if (
                card is not { WasCollected: false }
                || !AndroidHapticsCardLandPatch.IsPlayerOwned(card)
            )
                return;

            var tracked = itemController;
            AndroidPatchHost.NotifyHapticCardCarpetPurchaseFly(
                (int)card.Size,
                () =>
                    tracked is { WasCollected: false }
                    && tracked != null
                    && tracked.isActiveAndEnabled
                    && tracked.CardAction() == CardController.CardActions.ToCarpet
            );
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(CardStashAnimationDriver), nameof(CardStashAnimationDriver.Play))]
internal static class AndroidHapticsCardStashPurchasePatch
{
    private static void Postfix(ItemController? itemController)
    {
        try
        {
            if (itemController is not { WasCollected: false } || itemController == null)
                return;
            var card = itemController.CardData;
            if (
                card is not { WasCollected: false }
                || !AndroidHapticsCardLandPatch.IsPlayerOwned(card)
            )
                return;

            var tracked = itemController;
            AndroidPatchHost.NotifyHapticCardStashPurchaseFly(() =>
                tracked is { WasCollected: false }
                && tracked != null
                && tracked.isActiveAndEnabled
                && tracked.CardAction() == CardController.CardActions.ToStash
            );
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(SoundPortraitHandler), "SoundPortraitAppear")]
internal static class AndroidHapticsPortraitAppearPatch
{
    private static void Postfix() => AndroidPatchHost.NotifyHapticPortraitAppeared();
}

[HarmonyPatch(typeof(SoundRewardHandler), "PlayRewardAppear")]
internal static class AndroidHapticsRewardAppearPatch
{
    private static void Postfix() => AndroidPatchHost.NotifyHapticRewardAppeared();
}

[HarmonyPatch(typeof(BaseCardBoardAnimationController), "PlayCardDealVFX")]
internal static class AndroidHapticsCardDealPatch
{
    private static void Prefix(CardController? controller)
    {
        try
        {
            if (controller is not { WasCollected: false } || controller == null)
                return;
            if (
                controller.TryCast<ItemController>() == null
                || controller.boardSection
                    != Il2CppBazaarBattleService.Models.BazaarBoard.ESections.Opponent
            )
                return;
            var card = controller.CardData;
            if (card is not { WasCollected: false })
                return;

            AndroidPatchHost.NotifyHapticCardDealt(
                (int)card.Size,
                (int)card.Tier,
                card.InstanceId?.Value
            );
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(BaseCardRevealAnimationDriver), "Play")]
internal static class AndroidHapticsSkillRevealPatch
{
    private static void Postfix(Il2CppSystem.Collections.Generic.List<CardController>? __0)
    {
        try
        {
            if (__0 is not { WasCollected: false } || __0 == null || __0.Count == 0)
                return;

            var skillIndex = 0;
            for (var i = 0; i < __0.Count; i++)
            {
                var controller = __0[i];
                if (
                    controller is not { WasCollected: false }
                    || controller == null
                    || controller.TryCast<SkillController>() == null
                )
                    continue;
                var card = controller.CardData;
                var tier = card is { WasCollected: false } ? (int)card.Tier : 0;
                var id = card is { WasCollected: false } ? card.InstanceId?.Value : null;
                AndroidPatchHost.NotifyHapticSkillRevealCard(skillIndex++, tier, id);
            }
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(HitStunAVFXMod), "StartHitStunFX")]
internal static class AndroidHapticsCombatHitStunPatch
{
    private static void Prefix(AbilityVFX? abilityVFX)
    {
        try
        {
            if (abilityVFX is not { WasCollected: false } || abilityVFX == null)
                return;
            var projectile = abilityVFX.projectile;
            if (projectile is not { WasCollected: false } || projectile == null)
                return;

            var travelTime = projectile.TravelTime;
            var pctHpLost = 0.35f;
            var isLethal = false;
            var data = abilityVFX.data;
            if (data is { WasCollected: false } && data.HealthBefore > 0f)
            {
                isLethal = data.HealthAfter <= 0f;
                pctHpLost = Math.Clamp(
                    (data.HealthBefore - Math.Max(data.HealthAfter, 0f)) / data.HealthBefore,
                    0.15f,
                    1.0f
                );
            }

            AndroidPatchHost.NotifyHapticCombatHitStun(travelTime, pctHpLost, isLethal);
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(LevelUpVisualController), "StartLevelUp")]
internal static class AndroidHapticsLevelUpPatch
{
    private static void Postfix(LevelUpVisualController? __instance)
    {
        var tracked = __instance;
        AndroidPatchHost.NotifyHapticLevelUpStarted(
            tracked is { WasCollected: false } && tracked != null
                ? () =>
                    tracked is { WasCollected: false }
                    && tracked != null
                    && tracked.isActiveAndEnabled
                    && tracked.ShouldUseTimeMachine()
                : null
        );
    }
}
