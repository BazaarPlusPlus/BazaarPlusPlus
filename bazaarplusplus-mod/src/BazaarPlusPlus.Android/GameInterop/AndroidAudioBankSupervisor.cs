using BazaarPlusPlus.Core.Audio;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2Cpp;
using Il2CppAssets.Scripts.Audio;
using Il2CppTheBazaar.AppFramework;

namespace BazaarPlusPlus.Android.GameInterop;

internal sealed class AndroidAudioBankSupervisor
{
    private float _nextTick;
    private nint _manager;
    private bool _idle;

    internal bool ConfirmIdle(bool idle)
    {
        var confirmed = _idle && idle;
        _idle = idle;
        return confirmed;
    }

    public void Tick(float now)
    {
        if (now < _nextTick)
            return;
        _nextTick = now + 1.5f;
        try
        {
            Services.TryGet<SoundManager>(out var manager);
            if (manager == null || SoundManager._quitting)
            {
                _idle = false;
                return;
            }
            if (_manager != manager.Pointer)
            {
                _manager = manager.Pointer;
                _idle = false;
                TuneVoiceCache(manager);
            }

            var lobby = AndroidLobbyScene.IsActive();
            var pendingMusic = AndroidSoundtrackWindowController.SnapshotPendingMusicBanks(manager);
            // A pending pair interrupts the idle streak even if one half is already registered.
            var quiet =
                lobby
                && manager._inFlightBankLoads is { Count: 0 }
                && manager._inFlightVOBankLoads is { Count: 0 }
                && pendingMusic.Count == 0;
            var sweepMusic = ConfirmIdle(quiet && manager.PlayingSoundTrackSO == null);
            if (!quiet)
                return;

            string[] core =
            [
                manager.MasterBank,
                manager.MasterAssetBank,
                manager.MasterStringsBank,
                manager.CommonBank,
                manager.CommonAssetBank,
                manager._boardAudioBank,
                .. AndroidSoundtrackWindowController.SnapshotExternalProtectedMusicBanks(manager),
            ];
            var count = sweepMusic ? SweepMusic(manager, core, pendingMusic) : 0;
            count += SweepTutorial(manager, core);
            if (count > 0)
                BppLog.InfoEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.audio.banks_swept"),
                    ("bank_count", count)
                );
        }
        catch (Exception ex)
        {
            _idle = false;
            BppLog.WarnEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.audio.sweep_failed"),
                ("error", ex.GetType().Name)
            );
        }
    }

    private static void TuneVoiceCache(SoundManager manager)
    {
        try
        {
            if (manager._voBankLru is { Count: 0, _capacity: 8 })
                manager._voBankLru = new VOBankLru(4);
        }
        catch (Exception ex)
        {
            // Older interop snapshots may lack the native constructor. Sweeps are independent.
            BppLog.WarnEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.audio.cache_tuning_failed"),
                ("error", ex.GetType().Name)
            );
        }
    }

    private static int SweepMusic(
        SoundManager manager,
        string[] core,
        IReadOnlyCollection<string> pendingMusic
    )
    {
        var banks = manager.Banks;
        if (banks == null)
            return 0;
        var music = new List<string>();
        foreach (var entry in banks.ToArray())
            if (entry.Value?.Type == FModBank.EBankType.Music)
                music.Add(entry.Key);
        var count = 0;
        foreach (var name in FmodBankPolicy.SelectMusicBanksForFullSweep(music, core, pendingMusic))
            if (manager.IsBankLoaded(name, false))
            {
                manager.UnloadRegisteredBank(name, banks);
                count++;
            }
        return count;
    }

    private static int SweepTutorial(SoundManager manager, string[] core)
    {
        var metadata = manager.TutorialBank;
        var asset = manager.TutorialAssetBank;
        if (
            FmodBankPolicy.IsProtectedBank(metadata, core)
            || FmodBankPolicy.IsProtectedBank(asset, core)
            || !manager.IsBankLoaded(metadata, false)
            || !manager.IsBankLoaded(asset, false)
            || manager.VOPlayer == null
        )
            return 0;
        if (manager.VOPlayer.IsTutorialVOPlaying())
            return 0;
        manager.UnloadBank(metadata, asset);
        return 2;
    }
}
