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

    internal static bool FullRunReplayPlayingStep =>
        FullRunReplayActive && Game.FullRunReplay.FullRunReplayGuard.LiveStep != null;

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
