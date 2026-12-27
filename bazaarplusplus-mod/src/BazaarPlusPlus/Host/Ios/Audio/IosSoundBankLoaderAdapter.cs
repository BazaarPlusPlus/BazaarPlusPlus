#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Core.Audio;
using TheBazaar;

namespace BazaarPlusPlus.Host.Ios.Audio;

internal static class IosSoundBankLoaderAdapter
{
    private static readonly SoundBankLoaderTracker Tracker = new(ex => AppLogger.LogException(ex));

    internal static void StartSoundBankLoaderAsync(SoundBankLoader? loader)
    {
        if (loader == null || SoundManager._quitting)
            return;

        var manager = loader._soundManager;
        var pair = new BankPair(
            loader.metadataBankName ?? string.Empty,
            loader.assetBankName ?? string.Empty
        );
        if (manager == null || !pair.IsValid)
            return;

        _ = Tracker.StartAsync(
            loader,
            pair,
            p => IosFmodBankPolicy.LoadSfxAsync(manager, p),
            p => UnloadLoaderPairIfUnprotected(manager, p),
            (p, elapsedMs) =>
                IosFmodBankPolicy.LogAsyncLoad(manager, "sound_bank_loader", p, elapsedMs)
        );
    }

    internal static void StopSoundBankLoader(SoundBankLoader? loader)
    {
        if (loader == null)
            return;

        var manager = loader._soundManager;
        Tracker.Stop(loader, p => UnloadLoaderPairIfUnprotected(manager, p));
    }

    private static void UnloadLoaderPairIfUnprotected(SoundManager? manager, BankPair pair)
    {
        if (manager == null || SoundManager._quitting || !pair.IsValid)
            return;

        var protectedBanks = IosFmodBankPolicy.CollectManagerProtectedBanks(manager);
        if (
            FmodBankPolicy.IsProtectedBank(pair.MetadataBank, protectedBanks)
            || FmodBankPolicy.IsProtectedBank(pair.AssetBank, protectedBanks)
        )
            return;

        if (
            manager.IsBankLoaded(pair.MetadataBank, isMetadata: false)
            && manager.IsBankLoaded(pair.AssetBank, isMetadata: false)
        )
        {
            manager.UnloadBank(pair.MetadataBank, pair.AssetBank);
        }
    }
}
