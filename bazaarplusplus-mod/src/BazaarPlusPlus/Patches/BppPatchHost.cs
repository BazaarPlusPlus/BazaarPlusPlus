#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Game.CombatReplay.PlaybackUi;

namespace BazaarPlusPlus.Patches;

internal static class BppPatchHost
{
    private static IBppServices? _services;
    private static BppPatchFeatures? _features;

    internal static bool FullRunReplayActive => Game.FullRunReplay.FullRunReplayGuard.IsActive;

    internal static bool PassFullRunEscape(bool popup, bool settings) =>
        Game.FullRunReplay.FullRunReplayTransport.PassNativeEscape(
            popup,
            settings,
            Game.FullRunReplay.DesktopFullRunReplayHud.OverlayOwnsEscape
        );

    internal static bool FullRunReplayPlayingStep =>
        FullRunReplayActive && Game.FullRunReplay.FullRunReplayGuard.IsPlayingLiveStep;

    internal static void OnReplayCombatStart() =>
        Game.CombatReplay.ReplayMusic.Session.OnReplayCombatStart();

    internal static long CurrentHapticDomainSequence() =>
        Game.Haptics.MobileHapticsObserver.CurrentDomainSequence();

    internal static void NotifyHapticUiButtonClicked() =>
        Game.Haptics.MobileHapticsObserver.NotifyUiButtonClicked();

    internal static void NotifyHapticCardFocused() =>
        Game.Haptics.MobileHapticsObserver.NotifyCardFocused();

    internal static void NotifyHapticQuickConfirmArmed() =>
        Game.Haptics.MobileHapticsObserver.NotifyQuickConfirmArmed();

    internal static void NotifyHapticQuickConfirmEnded() =>
        Game.Haptics.MobileHapticsObserver.NotifyQuickConfirmEnded();

    internal static void NotifyHapticCardLanded(
        int cardSize = 2,
        int cardTier = 0,
        string? cardInstanceId = null
    ) => Game.Haptics.MobileHapticsObserver.NotifyCardLanded(cardSize, cardTier, cardInstanceId);

    internal static void NotifyHapticCardDealt(
        int cardSize = 2,
        int cardTier = 0,
        string? cardInstanceId = null
    ) => Game.Haptics.MobileHapticsObserver.NotifyCardDealt(cardSize, cardTier, cardInstanceId);

    internal static void NotifyHapticSkillRevealCard(
        int index,
        int cardTier = 0,
        string? cardInstanceId = null
    ) => Game.Haptics.MobileHapticsObserver.NotifySkillRevealCard(index, cardTier, cardInstanceId);

    internal static void NotifyHapticRewardAppeared() =>
        Game.Haptics.MobileHapticsObserver.NotifyRewardAppeared();

    internal static void NotifyHapticPortraitAppeared() =>
        Game.Haptics.MobileHapticsObserver.NotifyPortraitAppeared();

    internal static void NotifyHapticEncounterClickSlam(
        long slamDelayMs,
        Func<bool>? isValid = null
    ) => Game.Haptics.MobileHapticsObserver.NotifyEncounterClickSlam(slamDelayMs, isValid);

    internal static void NotifyHapticSkillPurchaseFly(
        int skillTier,
        Func<bool>? isValid = null,
        bool isFusion = false,
        string? skillTemplateId = null
    ) =>
        Game.Haptics.MobileHapticsObserver.NotifySkillPurchaseFly(
            skillTier,
            isValid,
            isFusion,
            skillTemplateId
        );

    internal static void NotifyHapticSkillUpgraded(
        string? skillTemplateId = null,
        bool suppressedByBoardAnim = false
    ) =>
        Game.Haptics.MobileHapticsObserver.NotifySkillUpgraded(
            skillTemplateId,
            suppressedByBoardAnim
        );

    internal static void NotifyHapticCardCarpetPurchaseFly(
        int cardSize,
        Func<bool>? isValid = null
    ) => Game.Haptics.MobileHapticsObserver.NotifyCardCarpetPurchaseFly(cardSize, isValid);

    internal static void NotifyHapticCardStashPurchaseFly(Func<bool>? isValid = null) =>
        Game.Haptics.MobileHapticsObserver.NotifyCardStashPurchaseFly(isValid);

    internal static void NotifyHapticCardStashFlash() =>
        Game.Haptics.MobileHapticsObserver.NotifyCardStashFlash();

    internal static void NotifyHapticFusionBurst() =>
        Game.Haptics.MobileHapticsObserver.NotifyFusionBurst();

    internal static void NotifyHapticHeavyBoardSlam(int cardSize) =>
        Game.Haptics.MobileHapticsObserver.NotifyHeavyBoardSlam(cardSize);

    internal static void NotifyHapticCardUpgraded() =>
        Game.Haptics.MobileHapticsObserver.NotifyCardUpgraded();

    internal static void NotifyHapticCardEnchanted() =>
        Game.Haptics.MobileHapticsObserver.NotifyCardEnchanted();

    internal static void NotifyHapticCombatHitStun(
        float travelTimeSec,
        float pctHpLost,
        bool isLethal
    ) => Game.Haptics.MobileHapticsObserver.NotifyCombatHitStun(travelTimeSec, pctHpLost, isLethal);

    internal static void NotifyHapticLevelUpStarted(Func<bool>? isValid = null) =>
        Game.Haptics.MobileHapticsObserver.NotifyLevelUpStarted(isValid);

    internal static EHero? ReplayPlayerHero => ReplayPlayerHeroOverride.Current;

    public static IBppServices Services =>
        _services
        ?? throw new InvalidOperationException(
            "BppPatchHost.Install must be called before patches run."
        );

    internal static BppPatchFeatures Features =>
        _features
        ?? throw new InvalidOperationException(
            "BppPatchHost.Install must be called before feature patches run."
        );

    internal static bool TryGetFeatures(out BppPatchFeatures? features)
    {
        features = _features;
        return features != null;
    }

    public static void Install(IBppServices services, BppPatchFeatures features)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _features = features ?? throw new ArgumentNullException(nameof(features));
    }

    public static void Reset()
    {
        _features?.CollectionOwnership?.Reset();
        _features?.HistoryMenu?.Dispose();
        _services = null;
        _features = null;
    }
}
