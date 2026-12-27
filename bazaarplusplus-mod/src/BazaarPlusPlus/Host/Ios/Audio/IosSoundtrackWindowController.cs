#pragma warning disable CS0436
#nullable enable
using System.Collections;
using System.Runtime.CompilerServices;
using Assets.Scripts.Audio;
using BazaarPlusPlus.Core.Audio;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace BazaarPlusPlus.Host.Ios.Audio;

internal static class IosSoundtrackWindowController
{
    internal static readonly TimeSpan NextTrackPreloadDelay = TimeSpan.FromSeconds(5.0);

    private static readonly BppLogEvent MusicWindowUnloadedEvent = new(
        BppLogFeatureScope.Touch,
        "touch.fmod_bank.music_unloaded"
    );
    private static readonly BppLogEvent MusicTrackLoadedEvent = new(
        BppLogFeatureScope.Touch,
        "touch.fmod_bank.music_loaded"
    );
    private static readonly BppLogEvent MusicSweepCompletedEvent = new(
        BppLogFeatureScope.Touch,
        "touch.fmod_bank.music_sweep"
    );

    private static readonly ConditionalWeakTable<
        SoundManager,
        MusicBankOwnershipState
    > ManagerStates = new();

    internal static void StartLoadSoundtrack(SoundManager? manager, SoundtrackSO? boardSoundtrack)
    {
        if (manager == null)
            return;

        if (boardSoundtrack == null)
        {
            AppLogger.LogError(
                "Attempted to play a null BoardSoundtrack, did you forget to set this board in Unity?",
                preciseTime: true
            );
            return;
        }

        _ = LoadSoundtrackWindowedAsync(manager, boardSoundtrack);
    }

    internal static void OnSoundtrackTrackPlayed(SoundManager? manager, uint trackIndex)
    {
        if (manager == null || SoundManager._quitting)
            return;

        var soundtrack = manager.PlayingSoundTrackSO;
        if (
            soundtrack == null
            || soundtrack.MusicTracks == null
            || soundtrack.MusicTracks.Length == 0
        )
            return;

        if (trackIndex >= soundtrack.MusicTracks.Length)
            return;

        if (manager.MusicPlayer == null || !manager.MusicPlayer.MusicEvent.hasHandle())
            return;

        var state = ManagerStates.GetOrCreateValue(manager);
        var (session, windowGen) = state.BeginMusicWindow();

        // Defer bank unloading and next-track preloading by 1 frame so we never invoke
        // Bank.unload() re-entrantly inside FMOD's deferred EVENT_CALLBACK dispatch.
        manager.StartCoroutine(
            MaintainMusicWindowNextFrame(manager, soundtrack, (int)trackIndex, session, windowGen)
        );
    }

    internal static void OnSoundtrackUnloaded(SoundManager? manager)
    {
        if (manager == null)
            return;

        var state = ManagerStates.GetOrCreateValue(manager);
        // UnloadSoundTrack() has already relinquished manager._playlistLoadHandle synchronously.
        state.MarkPlaylistHandleRelinquished();
        state.InvalidateSoundtrackSession();

        if (!SoundManager._quitting)
            SweepResidualMusicBanks(manager, state, "unload_soundtrack");
    }

    internal static void OnMenuAudioStarted(SoundManager? manager)
    {
        if (manager == null || SoundManager._quitting)
            return;

        var state = ManagerStates.GetOrCreateValue(manager);
        // Confirmed menu entry invalidates any pending gameplay soundtrack load so an in-flight
        // Addressables SoundTrackSO load cannot start gameplay music after returning to Main Menu.
        state.InvalidateSoundtrackSession();
        manager.CancelSoundtrackLoad();

        if (manager.PlayingSoundTrackSO != null)
        {
            manager.UnloadSoundTrack();
            return;
        }

        if (state.TryClaimAnyPlaylistHandleRelease())
            manager.ReleasePlaylistHandle();

        SweepResidualMusicBanks(manager, state, "main_menu");
    }

    private static async Task LoadSoundtrackWindowedAsync(
        SoundManager manager,
        SoundtrackSO boardSoundtrack
    )
    {
        manager.UnloadSoundTrack();
        var state = ManagerStates.GetOrCreateValue(manager);
        var session = state.BeginSoundtrackSession();

        var loadCts = new CancellationTokenSource();
        manager._soundtrackLoadCts = loadCts;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            loadCts.Token,
            manager.destroyCancellationToken
        );

        try
        {
            await SoundtrackWindowPolicy.RunSoundtrackLoadAsync(
                state,
                session,
                linkedCts.Token,
                new PlaylistAdapter(manager, state, boardSoundtrack)
            );
        }
        catch (OperationCanceledException)
        {
            if (manager != null && state.TryClaimPlaylistHandleRelease(session))
                manager.ReleasePlaylistHandle();
        }
        catch (Exception ex)
        {
            AppLogger.LogException(ex);
            if (manager != null && state.IsCurrentSession(session))
                manager.PlayingSoundTrackSO = null;
            if (manager != null && state.TryClaimPlaylistHandleRelease(session))
                manager.ReleasePlaylistHandle();
        }
    }

    private static IEnumerator MaintainMusicWindowNextFrame(
        SoundManager manager,
        SoundtrackSO expectedSoundtrack,
        int expectedTrackIndex,
        int session,
        int windowGen
    )
    {
        yield return null;

        if (manager == null || SoundManager._quitting)
            yield break;

        var state = ManagerStates.GetOrCreateValue(manager);
        if (!state.IsCurrentWindow(session, windowGen))
            yield break;

        if (
            !ReferenceEquals(manager.PlayingSoundTrackSO, expectedSoundtrack)
            || (int)manager.TrackIndex != expectedTrackIndex
        )
            yield break;

        var tracks = ExtractTrackPairs(expectedSoundtrack);
        var loaded = SnapshotLoadedBanks(manager);
        var protectedBanks = IosFmodBankPolicy.CollectManagerProtectedBanks(manager);
        var pending = state.SnapshotPendingMusicBanks();
        var plan = SoundtrackWindowPolicy.PlanMusicWindow(
            tracks,
            expectedTrackIndex,
            loaded,
            protectedBanks,
            pending,
            state.GetPreloadedTrackPair()
        );

        var unloadedCount = 0;
        for (var i = 0; i < plan.InactiveTrackPairsToUnload.Count; i++)
        {
            var pair = plan.InactiveTrackPairsToUnload[i];
            if (
                manager.IsBankLoaded(pair.MetadataBank, isMetadata: false)
                && manager.IsBankLoaded(pair.AssetBank, isMetadata: false)
            )
            {
                manager.UnloadBank(pair.MetadataBank, pair.AssetBank);
                unloadedCount += 2;
            }
        }

        for (var i = 0; i < plan.OrphanedMusicBanksToUnload.Count; i++)
        {
            var orphan = plan.OrphanedMusicBanksToUnload[i];
            if (manager.Banks.ContainsKey(orphan))
            {
                manager.UnloadRegisteredBank(orphan, manager.Banks);
                unloadedCount++;
            }
        }

        if (unloadedCount > 0)
        {
            BppLog.InfoEvent(
                MusicWindowUnloadedEvent,
                ("soundtrack", expectedSoundtrack.name),
                ("active_track", expectedTrackIndex),
                ("next_track", plan.NextTrackIndex ?? -1),
                ("unloaded_banks", unloadedCount),
                ("resident_music_banks", CountResidentMusicBanks(manager)),
                ("resident_banks", manager.Banks.Count)
            );
        }

        var candidates = SoundtrackWindowPolicy.BuildPreloadCandidateOrder(
            tracks,
            expectedTrackIndex,
            SnapshotLoadedBanks(manager)
        );
        if (candidates.Count > 0)
        {
            _ = PreloadNextTrackAsync(
                manager,
                state,
                expectedSoundtrack,
                candidates,
                session,
                windowGen
            );
        }
    }

    private static async Task PreloadNextTrackAsync(
        SoundManager manager,
        MusicBankOwnershipState state,
        SoundtrackSO expectedSoundtrack,
        IReadOnlyList<PreloadCandidate> candidates,
        int session,
        int windowGen
    )
    {
        try
        {
            var cts = manager._soundtrackLoadCts;
            if (cts != null && !cts.IsCancellationRequested)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                    cts.Token,
                    manager.destroyCancellationToken
                );
                await Task.Delay(NextTrackPreloadDelay, linked.Token);
            }
            else
            {
                await Task.Delay(NextTrackPreloadDelay, manager.destroyCancellationToken);
            }

            await SoundtrackWindowPolicy.PreloadNextTrackWithFallbackAsync(
                state,
                session,
                windowGen,
                candidates,
                new PreloadAdapter(manager, state, expectedSoundtrack)
            );
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            AppLogger.LogException(ex);
        }
    }

    private static void SweepResidualMusicBanks(
        SoundManager manager,
        MusicBankOwnershipState state,
        string reason
    )
    {
        var protectedBanks = IosFmodBankPolicy.CollectManagerProtectedBanks(manager);
        var loaded = SnapshotLoadedBanks(manager);
        var pending = state.SnapshotPendingMusicBanks();
        var toUnload = SoundtrackWindowPolicy.SelectMusicBanksForFullSweep(
            loaded,
            protectedBanks,
            pending
        );
        if (toUnload.Count == 0)
            return;

        var unloaded = 0;
        for (var i = 0; i < toUnload.Count; i++)
        {
            var bankName = toUnload[i];
            if (manager.Banks.ContainsKey(bankName))
            {
                manager.UnloadRegisteredBank(bankName, manager.Banks);
                unloaded++;
            }
        }

        if (unloaded > 0)
        {
            BppLog.InfoEvent(
                MusicSweepCompletedEvent,
                ("reason", reason),
                ("unloaded_banks", unloaded),
                ("resident_music_banks", CountResidentMusicBanks(manager)),
                ("resident_banks", manager.Banks.Count)
            );
        }
    }

    private static void ReconcileMusicPair(
        SoundManager? manager,
        MusicBankOwnershipState state,
        BankPair pair
    )
    {
        if (manager == null || SoundManager._quitting)
            return;

        var protectedBanks = IosFmodBankPolicy.CollectManagerProtectedBanks(manager);
        var loaded = SnapshotLoadedBanks(manager);
        var pending = state.SnapshotPendingMusicBanks();
        var soundtrack = manager.PlayingSoundTrackSO;
        var keepBanks = SoundtrackWindowPolicy.BuildMusicKeepSet(
            soundtrack == null ? null : ExtractTrackPairs(soundtrack),
            (int)manager.TrackIndex,
            state.GetPreloadedTrackPair()
        );
        var toUnload = SoundtrackWindowPolicy.SelectHalfBanksToUnloadOnReconcile(
            pair,
            loaded,
            keepBanks,
            pending,
            protectedBanks
        );
        for (var i = 0; i < toUnload.Count; i++)
        {
            var bankName = toUnload[i];
            if (manager.Banks.ContainsKey(bankName))
                manager.UnloadRegisteredBank(bankName, manager.Banks);
        }
    }

    private static List<BankPair> ExtractTrackPairs(SoundtrackSO soundtrack)
    {
        var count = soundtrack.MusicTracks?.Length ?? 0;
        var pairs = new List<BankPair>(count);
        for (uint i = 0; i < count; i++)
        {
            pairs.Add(
                new BankPair(
                    soundtrack.TrackBankName(i, isAssetBank: false),
                    soundtrack.TrackBankName(i, isAssetBank: true)
                )
            );
        }
        return pairs;
    }

    private static List<LoadedBankSnapshot> SnapshotLoadedBanks(SoundManager manager)
    {
        var snapshot = new List<LoadedBankSnapshot>(manager.Banks.Count);
        foreach (var kvp in manager.Banks)
        {
            if (kvp.Value != null)
                snapshot.Add(new LoadedBankSnapshot(kvp.Key, MapBankCategory(kvp.Value.Type)));
        }
        return snapshot;
    }

    private static BankCategory MapBankCategory(FModBank.EBankType type) =>
        type switch
        {
            FModBank.EBankType.Master => BankCategory.Master,
            FModBank.EBankType.Music => BankCategory.Music,
            FModBank.EBankType.Vo => BankCategory.Vo,
            _ => BankCategory.Sfx,
        };

    private static int CountResidentMusicBanks(SoundManager manager)
    {
        var count = 0;
        foreach (var kvp in manager.Banks)
        {
            if (kvp.Value != null && kvp.Value.Type == FModBank.EBankType.Music)
                count++;
        }
        return count;
    }

    private abstract class AudioAdapter(
        SoundManager soundManager,
        MusicBankOwnershipState musicOwnership
    ) : ISoundtrackAudioAdapter
    {
        protected SoundManager Manager { get; } = soundManager;
        protected MusicBankOwnershipState Ownership { get; } = musicOwnership;

        public Task<bool> LoadBankPairAsync(BankPair pair) =>
            Manager == null || SoundManager._quitting
                ? Task.FromResult(false)
                : Manager.LoadBankAsync(
                    FModBank.EBankType.Music,
                    pair.MetadataBank,
                    pair.AssetBank
                );

        public void ReconcileMusicPair(BankPair pair) =>
            IosSoundtrackWindowController.ReconcileMusicPair(Manager, Ownership, pair);
    }

    private sealed class PlaylistAdapter(
        SoundManager manager,
        MusicBankOwnershipState ownership,
        SoundtrackSO boardSoundtrack
    ) : AudioAdapter(manager, ownership), ISoundtrackPlaylistAdapter<SoundtrackSO>
    {
        public async Task<SoundtrackSO?> LoadPlaylistAsync(
            int session,
            CancellationToken cancellationToken
        )
        {
            var playlistLoadHandle = Addressables.LoadAssetAsync<SoundtrackSO>(
                boardSoundtrack.SoundtrackPath
            );
            Manager._playlistLoadHandle = playlistLoadHandle;
            Ownership.RegisterPlaylistHandle(session);
            await playlistLoadHandle.Task;
            cancellationToken.ThrowIfCancellationRequested();
            if (SoundManager._quitting || Manager == null)
                return null;
            if (
                playlistLoadHandle.Status != AsyncOperationStatus.Succeeded
                || playlistLoadHandle.Result == null
            )
            {
                AppLogger.LogError(
                    "Failed to load SoundTrackSO at path " + boardSoundtrack.SoundtrackPath + ".",
                    preciseTime: true
                );
                return null;
            }
            return playlistLoadHandle.Result;
        }

        public void ReleasePlaylistHandle()
        {
            if (Manager != null)
                Manager.ReleasePlaylistHandle();
        }

        public BankPair? GetInitialTrackPair(SoundtrackSO playlist)
        {
            if (playlist.MusicTracks == null || playlist.MusicTracks.Length == 0)
            {
                AppLogger.LogError("null or empty PlayingSoundTrackSO.", preciseTime: true);
                return null;
            }
            return new BankPair(
                playlist.TrackBankName(0u, isAssetBank: false),
                playlist.TrackBankName(0u, isAssetBank: true)
            );
        }

        public void ActivatePlaylist(SoundtrackSO playlist)
        {
            Manager.PlayingSoundTrackSO = playlist;
            Manager.TrackIndex = 0u;
        }

        public void PlayInitialTrack(SoundtrackSO playlist, BankPair pair, long elapsedMs)
        {
            if (SoundManager._quitting || Manager == null)
                return;
            BppLog.InfoEvent(
                MusicTrackLoadedEvent,
                ("stage", "initial"),
                ("soundtrack", playlist.name),
                ("track_index", 0),
                ("track_count", playlist.MusicTracks.Length),
                ("metadata_bank", pair.MetadataBank),
                ("asset_bank", pair.AssetBank),
                ("elapsed_ms", elapsedMs),
                ("resident_music_banks", CountResidentMusicBanks(Manager)),
                ("resident_banks", Manager.Banks.Count)
            );

            // PlayTrack triggers our PlayTrack postfix, which maintains the 2-track sliding
            // window (unloads inactive music banks and preloads the next track).
            Manager.PlayTrack(0u);
        }
    }

    private sealed class PreloadAdapter(
        SoundManager manager,
        MusicBankOwnershipState ownership,
        SoundtrackSO expectedSoundtrack
    ) : AudioAdapter(manager, ownership), ISoundtrackPreloadAdapter
    {
        public bool IsWindowStillValid() =>
            Manager != null
            && !SoundManager._quitting
            && ReferenceEquals(Manager.PlayingSoundTrackSO, expectedSoundtrack);

        public void LogException(Exception exception) => AppLogger.LogException(exception);

        public void OnPreloaded(PreloadCandidate candidate, long elapsedMs)
        {
            if (Manager == null || SoundManager._quitting)
                return;
            BppLog.InfoEvent(
                MusicTrackLoadedEvent,
                ("stage", "preload_next"),
                ("soundtrack", expectedSoundtrack.name),
                ("track_index", candidate.TrackIndex),
                ("metadata_bank", candidate.Pair.MetadataBank),
                ("asset_bank", candidate.Pair.AssetBank),
                ("elapsed_ms", elapsedMs),
                ("resident_music_banks", CountResidentMusicBanks(Manager)),
                ("resident_banks", Manager.Banks.Count)
            );
        }
    }
}
