#pragma warning disable CS0436
#nullable enable
using Assets.Scripts.Audio;
using BazaarPlusPlus.Core.Audio;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;

namespace BazaarPlusPlus.Host.Ios.Audio;

internal static class IosFmodBankPolicy
{
    private static readonly BppLogEvent AsyncBankLoadEvent = new(
        BppLogFeatureScope.Touch,
        "touch.fmod_bank.async_load"
    );

    internal static Task<bool> LoadSfxAsync(SoundManager manager, BankPair pair) =>
        manager == null || SoundManager._quitting
            ? Task.FromResult(false)
            : manager.LoadBankAsync(FModBank.EBankType.SFX, pair.MetadataBank, pair.AssetBank);

    internal static void LogAsyncLoad(
        SoundManager manager,
        string source,
        BankPair pair,
        long elapsedMs
    )
    {
        if (manager == null || SoundManager._quitting)
            return;
        BppLog.InfoEvent(
            AsyncBankLoadEvent,
            ("source", source),
            ("metadata_bank", pair.MetadataBank),
            ("asset_bank", pair.AssetBank),
            ("elapsed_ms", elapsedMs),
            ("resident_banks", manager.Banks.Count)
        );
    }

    internal static string[] CollectManagerProtectedBanks(SoundManager manager) =>
        [
            manager.MasterStringsBank ?? string.Empty,
            manager.MasterBank ?? string.Empty,
            manager.MasterAssetBank ?? string.Empty,
            manager.CommonBank ?? string.Empty,
            manager.CommonAssetBank ?? string.Empty,
        ];
}
