#pragma warning disable CS0436
#nullable enable
using BazaarGameClient.Domain.Models.Cards;
using BazaarPlusPlus.Game.Haptics;
using BazaarPlusPlus.Host;
using HarmonyLib;
using TheBazaar;
using TheBazaar.Game.Cards;
using TheBazaar.Game.Cards.Animation;
using UnityEngine.Playables;
using UnityEngine.UI;

namespace BazaarPlusPlus.Patches.Ios;

[HarmonyPatch(typeof(Button), "Press")]
internal static class IosHapticsButtonPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(Button __instance, out long __state)
    {
        __state =
            __instance != null && __instance.IsActive() && __instance.IsInteractable()
                ? BppPatchHost.CurrentHapticDomainSequence()
                : -1L;
    }

    [HarmonyPostfix]
    private static void Postfix(long __state)
    {
        if (__state >= 0L && BppPatchHost.CurrentHapticDomainSequence() == __state)
            BppPatchHost.NotifyHapticUiButtonClicked();
    }
}

[HarmonyPatch(typeof(Toggle), "InternalToggle")]
internal static class IosHapticsTogglePatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(Toggle __instance, out long __state)
    {
        __state =
            __instance != null && __instance.IsActive() && __instance.IsInteractable()
                ? BppPatchHost.CurrentHapticDomainSequence()
                : -1L;
    }

    [HarmonyPostfix]
    private static void Postfix(long __state)
    {
        if (__state >= 0L && BppPatchHost.CurrentHapticDomainSequence() == __state)
            BppPatchHost.NotifyHapticUiButtonClicked();
    }
}

[HarmonyPatch(typeof(CardController), "Select", new Type[0])]
internal static class IosHapticsCardFocusPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(CardController __instance, out bool __state) =>
        __state = __instance != null && __instance.IsCursorOverCard;

    [HarmonyPostfix]
    private static void Postfix(CardController __instance, bool __state)
    {
        if (
            !__state
            && __instance != null
            && __instance.IsCardVisible
            && __instance.IsCursorOverCard
        )
            BppPatchHost.NotifyHapticCardFocused();
    }
}

[HarmonyPatch(typeof(QuickConfirmDragPresenter), "SetState")]
internal static class IosHapticsQuickConfirmPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(QuickConfirmDragPresenter __instance, out bool __state) =>
        __state = __instance != null && __instance.IsArmed;

    [HarmonyPostfix]
    private static void Postfix(QuickConfirmDragPresenter __instance, bool __state)
    {
        var armed = __instance != null && __instance.IsArmed;
        if (!__state && armed)
            BppPatchHost.NotifyHapticQuickConfirmArmed();
        else if (__state && !armed)
            BppPatchHost.NotifyHapticQuickConfirmEnded();
    }
}

[HarmonyPatch(typeof(CardVFXController), nameof(CardVFXController.PlayCardVFX))]
internal static class IosHapticsCardLandPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    internal static bool IsPlayerOwned(Card card)
    {
        var player = Data.Run?.Player;
        return player != null && ReferenceEquals(card.Owner, player);
    }

    [HarmonyPrefix]
    private static void Prefix(CardVFXController? __instance, string? vfxName)
    {
        if (__instance == null || string.IsNullOrEmpty(vfxName))
            return;

        try
        {
            if (string.Equals(vfxName, "Impact", StringComparison.Ordinal))
            {
                var controller = __instance.GetComponent<CardController>();
                var card = controller != null ? controller.CardData : null;
                if (card == null)
                    return;

                if (controller!.CardAction() == CardController.CardActions.ToFuse)
                    BppPatchHost.NotifyHapticHeavyBoardSlam((int)card.Size);
                else
                    BppPatchHost.NotifyHapticCardLanded(
                        (int)card.Size,
                        (int)card.Tier,
                        card.InstanceId.ToString()
                    );
                return;
            }

            if (string.Equals(vfxName, "Fusion", StringComparison.Ordinal))
            {
                BppPatchHost.NotifyHapticFusionBurst();
                return;
            }

            if (
                string.Equals(vfxName, "CardToStashFlash", StringComparison.Ordinal)
                || string.Equals(vfxName, "ToStashFlash", StringComparison.Ordinal)
            )
            {
                BppPatchHost.NotifyHapticCardStashFlash();
                return;
            }

            if (string.Equals(vfxName, "EnchantDustFall", StringComparison.Ordinal))
            {
                var controller = __instance.GetComponent<CardController>();
                var card = controller != null ? controller.CardData : null;
                BppPatchHost.NotifyHapticHeavyBoardSlam(card != null ? (int)card.Size : 2);
            }
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(CardVFXController), nameof(CardVFXController.PlayCardUpgradeVFX))]
internal static class IosHapticsCardUpgradeVfxPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix() => BppPatchHost.NotifyHapticCardUpgraded();
}

[HarmonyPatch(typeof(ItemController), nameof(ItemController.OnEnchanted))]
internal static class IosHapticsCardEnchantedPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(ItemController? __instance)
    {
        try
        {
            if (
                __instance != null
                && __instance.CardAction() == CardController.CardActions.ToEnchant
            )
                BppPatchHost.NotifyHapticCardEnchanted();
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(
    typeof(EncounterCardClickPresentation),
    nameof(EncounterCardClickPresentation.PlayClickPresentation)
)]
internal static class IosHapticsEncounterClickPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix(EncounterCardClickPresentation? __instance)
    {
        if (__instance == null)
            return;

        try
        {
            var directors = __instance.GetComponentsInChildren<PlayableDirector>(true);
            PlayableDirector? playing = null;
            for (var i = 0; i < directors.Length; i++)
            {
                if (directors[i] != null && directors[i].state == PlayState.Playing)
                {
                    playing = directors[i];
                    break;
                }
            }
            if (playing == null)
                return;

            var assetName = playing.playableAsset != null ? playing.playableAsset.name : null;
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
            BppPatchHost.NotifyHapticEncounterClickSlam(
                slamDelayMs,
                () =>
                    trackedDirector != null
                    && trackedDirector.isActiveAndEnabled
                    && trackedDirector.state == PlayState.Playing
            );
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(SkillPurchaseAnimationDriver), nameof(SkillPurchaseAnimationDriver.Play))]
internal static class IosHapticsSkillPurchasePatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix(CardController? itemController)
    {
        try
        {
            var card = itemController != null ? itemController.CardData : null;
            if (card == null || !IosHapticsCardLandPatch.IsPlayerOwned(card))
                return;

            var tracked = itemController!;
            var isFusion = tracked.CardAction() == CardController.CardActions.ToFuse;
            BppPatchHost.NotifyHapticSkillPurchaseFly(
                (int)card.Tier,
                () => tracked != null && tracked.isActiveAndEnabled,
                isFusion,
                card.TemplateId.ToString()
            );
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(SkillPresentationManager), nameof(SkillPresentationManager.PlayUpdateImpact))]
internal static class IosHapticsSkillUpdatePatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix(SkillPresentationManager? __instance)
    {
        try
        {
            if (
                __instance == null
                || __instance.SelectedPresentationType
                    != SkillPresentationManager.PresentationType.Player
            )
                return;

            var board = Singleton<BoardManager>.Instance;
            var suppressedByBoardAnim = board != null && board.IsPlayingUpgradeOrFuseAnimation;
            var currentSkill = __instance._currentSkill;
            var card = currentSkill != null ? currentSkill.Card : null;
            var skillTemplateId = card != null ? card.TemplateId.ToString() : null;
            BppPatchHost.NotifyHapticSkillUpgraded(skillTemplateId, suppressedByBoardAnim);
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(
    typeof(CardPlayerCarpetAnimationDriver),
    nameof(CardPlayerCarpetAnimationDriver.Play)
)]
internal static class IosHapticsCardCarpetPurchasePatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix(ItemController? itemController)
    {
        try
        {
            var card = itemController != null ? itemController.CardData : null;
            if (card == null || !IosHapticsCardLandPatch.IsPlayerOwned(card))
                return;

            var tracked = itemController!;
            BppPatchHost.NotifyHapticCardCarpetPurchaseFly(
                (int)card.Size,
                () =>
                    tracked != null
                    && tracked.isActiveAndEnabled
                    && tracked.CardAction() == CardController.CardActions.ToCarpet
            );
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(CardStashAnimationDriver), nameof(CardStashAnimationDriver.Play))]
internal static class IosHapticsCardStashPurchasePatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix(ItemController? itemController)
    {
        try
        {
            var card = itemController != null ? itemController.CardData : null;
            if (card == null || !IosHapticsCardLandPatch.IsPlayerOwned(card))
                return;

            var tracked = itemController!;
            BppPatchHost.NotifyHapticCardStashPurchaseFly(() =>
                tracked != null
                && tracked.isActiveAndEnabled
                && tracked.CardAction() == CardController.CardActions.ToStash
            );
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(SoundPortraitHandler), "SoundPortraitAppear")]
internal static class IosHapticsPortraitAppearPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix() => BppPatchHost.NotifyHapticPortraitAppeared();
}

[HarmonyPatch(typeof(SoundRewardHandler), "PlayRewardAppear")]
internal static class IosHapticsRewardAppearPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix() => BppPatchHost.NotifyHapticRewardAppeared();
}

[HarmonyPatch(typeof(BaseCardBoardAnimationController), "PlayCardDealVFX")]
internal static class IosHapticsCardDealPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(CardController? controller)
    {
        try
        {
            if (
                controller is not ItemController
                || controller.boardSection
                    != BazaarBattleService.Models.BazaarBoard.ESections.Opponent
            )
                return;
            var card = controller.CardData;
            if (card == null)
                return;

            BppPatchHost.NotifyHapticCardDealt(
                (int)card.Size,
                (int)card.Tier,
                card.InstanceId.ToString()
            );
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(BaseCardRevealAnimationDriver), "Play")]
internal static class IosHapticsSkillRevealPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix(List<CardController>? __0)
    {
        try
        {
            if (__0 == null || __0.Count == 0)
                return;

            var skillIndex = 0;
            for (var i = 0; i < __0.Count; i++)
            {
                if (__0[i] is not SkillController skill)
                    continue;
                var card = skill.CardData;
                var tier = card != null ? (int)card.Tier : 0;
                var id = card != null ? card.InstanceId.ToString() : null;
                BppPatchHost.NotifyHapticSkillRevealCard(skillIndex++, tier, id);
            }
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(HitStunAVFXMod), "StartHitStunFX")]
internal static class IosHapticsCombatHitStunPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPrefix]
    private static void Prefix(AbilityVFX? abilityVFX)
    {
        try
        {
            if (abilityVFX == null || abilityVFX.projectile == null)
                return;

            var travelTime = abilityVFX.projectile.TravelTime;
            var pctHpLost = 0.35f;
            var isLethal = false;
            var data = abilityVFX.data;
            if (data != null && data.HealthBefore > 0f)
            {
                isLethal = data.HealthAfter <= 0f;
                pctHpLost = Math.Clamp(
                    (data.HealthBefore - Math.Max(data.HealthAfter, 0f)) / data.HealthBefore,
                    0.15f,
                    1.0f
                );
            }

            BppPatchHost.NotifyHapticCombatHitStun(travelTime, pctHpLost, isLethal);
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(LevelUpVisualController), "StartLevelUp")]
internal static class IosHapticsLevelUpPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => HostPlatformKey.IsIos;

    [HarmonyPostfix]
    private static void Postfix(LevelUpVisualController? __instance)
    {
        var tracked = __instance;
        BppPatchHost.NotifyHapticLevelUpStarted(
            tracked != null
                ? () =>
                    tracked != null && tracked.isActiveAndEnabled && tracked.ShouldUseTimeMachine()
                : null
        );
    }
}
