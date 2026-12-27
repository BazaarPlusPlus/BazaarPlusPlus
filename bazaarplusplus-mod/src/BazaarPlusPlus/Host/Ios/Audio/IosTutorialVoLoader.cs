#pragma warning disable CS0436
#nullable enable
using System.Runtime.CompilerServices;
using BazaarPlusPlus.Core.Audio;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;

namespace BazaarPlusPlus.Host.Ios.Audio;

internal static class IosTutorialVoLoader
{
    private static readonly BppLogEvent TutorialVoUnloadedEvent = new(
        BppLogFeatureScope.Touch,
        "touch.fmod_bank.tutorial_unloaded"
    );

    private static readonly ConditionalWeakTable<SoundManager, TutorialVoCoordinator> Coordinators =
        new();

    private static TutorialVoCoordinator For(SoundManager manager) =>
        Coordinators.GetValue(
            manager,
            static _ => new TutorialVoCoordinator(ex => AppLogger.LogException(ex))
        );

    internal static void StartLoadTutorialVoAsync(SoundManager? manager)
    {
        if (manager == null || SoundManager._quitting)
            return;

        var meta = manager.TutorialBank;
        var asset = manager.TutorialAssetBank;
        var pair = new BankPair(meta ?? string.Empty, asset ?? string.Empty);
        if (!pair.IsValid)
            return;

        _ = For(manager)
            .RequestLoadAsync(
                pair,
                p =>
                    manager != null
                    && !SoundManager._quitting
                    && manager.IsBankLoaded(p.MetadataBank, isMetadata: false)
                    && manager.IsBankLoaded(p.AssetBank, isMetadata: false),
                p => IosFmodBankPolicy.LoadSfxAsync(manager, p),
                p => ReconcileUnloadTutorialPair(manager, p, logUnload: false),
                (p, elapsedMs) =>
                    IosFmodBankPolicy.LogAsyncLoad(manager, "tutorial_vo", p, elapsedMs)
            );
    }

    internal static void UnloadTutorialVo(SoundManager? manager)
    {
        if (manager == null || SoundManager._quitting)
            return;

        var meta = manager.TutorialBank;
        var asset = manager.TutorialAssetBank;
        var pair = new BankPair(meta ?? string.Empty, asset ?? string.Empty);
        if (!pair.IsValid)
            return;

        For(manager).Unload(pair, p => ReconcileUnloadTutorialPair(manager, p, logUnload: true));
    }

    private static void ReconcileUnloadTutorialPair(
        SoundManager? manager,
        BankPair pair,
        bool logUnload
    )
    {
        if (manager == null || SoundManager._quitting || !pair.IsValid)
            return;

        var protectedBanks = IosFmodBankPolicy.CollectManagerProtectedBanks(manager);
        if (
            FmodBankPolicy.IsProtectedBank(pair.MetadataBank, protectedBanks)
            || FmodBankPolicy.IsProtectedBank(pair.AssetBank, protectedBanks)
        )
            return;

        var unloadedAny = false;
        if (
            manager.IsBankLoaded(pair.MetadataBank, isMetadata: false)
            && manager.IsBankLoaded(pair.AssetBank, isMetadata: false)
        )
        {
            manager.UnloadBank(pair.MetadataBank, pair.AssetBank);
            unloadedAny = true;
        }
        else
        {
            if (manager.Banks.ContainsKey(pair.MetadataBank))
            {
                manager.UnloadRegisteredBank(pair.MetadataBank, manager.Banks);
                unloadedAny = true;
            }
            if (manager.Banks.ContainsKey(pair.AssetBank))
            {
                manager.UnloadRegisteredBank(pair.AssetBank, manager.Banks);
                unloadedAny = true;
            }
        }

        if (unloadedAny && logUnload)
        {
            BppLog.InfoEvent(
                TutorialVoUnloadedEvent,
                ("metadata_bank", pair.MetadataBank),
                ("asset_bank", pair.AssetBank),
                ("resident_banks", manager.Banks.Count)
            );
        }
    }
}
