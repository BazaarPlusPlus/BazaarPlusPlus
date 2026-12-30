#nullable enable
using System.Diagnostics;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Core.Audio;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2Cpp;
using Il2CppAssets.Scripts.Audio;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace BazaarPlusPlus.Android.GameInterop;

internal static class AndroidSoundtrackWindowController
{
    internal static readonly TimeSpan NextTrackPreloadDelay = TimeSpan.FromSeconds(5.0);
    private static readonly TimeSpan PlaylistLoadTimeout = TimeSpan.FromSeconds(30.0);

    private static readonly BppLogEvent MusicWindowUnloadedEvent = new(
        BppLogFeatureScope.Android,
        "android.audio.music_unloaded"
    );
    private static readonly BppLogEvent MusicTrackLoadedEvent = new(
        BppLogFeatureScope.Android,
        "android.audio.music_loaded"
    );
    private static readonly BppLogEvent MusicSweepCompletedEvent = new(
        BppLogFeatureScope.Android,
        "android.audio.music_sweep"
    );
    private static readonly BppLogEvent SoundtrackLoadFailedEvent = new(
        BppLogFeatureScope.Android,
        "android.audio.soundtrack_load_failed"
    );

    private static readonly object StateLock = new();
    private static nint _activeManagerPtr;
    private static ManagerSessionState? _activeState;

    internal static void StartLoadSoundtrack(SoundManager? manager, SoundtrackSO? boardSoundtrack)
    {
        if (!IsAlive(manager))
            return;

        if (!IsAlive(boardSoundtrack))
        {
            BppLog.WarnEvent(SoundtrackLoadFailedEvent, ("reason", "null_board_soundtrack"));
            return;
        }

        using (AndroidMainThread.Host.Enter())
            _ = LoadSoundtrackWindowedAsync(manager!, boardSoundtrack!);
    }

    internal static void OnSoundtrackTrackPlayed(SoundManager? manager, uint trackIndex)
    {
        if (!IsAlive(manager) || SoundManager._quitting)
            return;

        var soundtrack = manager!.PlayingSoundTrackSO;
        if (
            !IsAlive(soundtrack)
            || soundtrack!.MusicTracks == null
            || soundtrack.MusicTracks.Length == 0
        )
            return;

        if (trackIndex >= (uint)soundtrack.MusicTracks.Length)
            return;

        if (manager.MusicPlayer == null || !manager.MusicPlayer.MusicEvent.isValid())
            return;

        var entry = GetOrCreateState(manager.Pointer);
        var (session, windowGen) = entry.Ownership.BeginMusicWindow();
        var token = entry.CurrentSessionToken;

        // Defer bank unloading and next-track preloading by 1 frame so we never invoke
        // Bank.unload() re-entrantly inside FMOD's deferred EVENT_CALLBACK dispatch.
        using (AndroidMainThread.Host.Enter())
            _ = MaintainMusicWindowNextFrameAsync(
                manager,
                entry,
                soundtrack,
                (int)trackIndex,
                session,
                windowGen,
                token
            );
    }

    internal static void OnSoundtrackUnloaded(SoundManager? manager)
    {
        if (!IsAlive(manager))
            return;

        var entry = GetOrCreateState(manager!.Pointer);
        entry.CancelSessionCts();
        // UnloadSoundTrack() has already relinquished manager._playlistLoadHandle synchronously.
        entry.Ownership.MarkPlaylistHandleRelinquished();
        entry.Ownership.InvalidateSoundtrackSession();

        if (!SoundManager._quitting)
            SweepResidualMusicBanks(manager, entry.Ownership, "unload_soundtrack");
    }

    internal static void OnMenuAudioStarted(SoundManager? manager)
    {
        if (!IsAlive(manager) || SoundManager._quitting)
            return;

        var entry = GetOrCreateState(manager!.Pointer);
        entry.CancelSessionCts();
        entry.Ownership.InvalidateSoundtrackSession();
        manager.CancelSoundtrackLoad();

        if (IsAlive(manager.PlayingSoundTrackSO))
        {
            manager.UnloadSoundTrack();
            return;
        }

        if (entry.Ownership.TryClaimAnyPlaylistHandleRelease())
            manager.ReleasePlaylistHandle();

        SweepResidualMusicBanks(manager, entry.Ownership, "main_menu");
    }

    internal static HashSet<string> SnapshotPendingMusicBanks(SoundManager? manager)
    {
        if (!IsAlive(manager))
            return new HashSet<string>(StringComparer.Ordinal);
        return SnapshotPendingMusicBanks(manager!.Pointer);
    }

    internal static HashSet<string> SnapshotPendingMusicBanks(nint managerPointer)
    {
        ManagerSessionState? state;
        lock (StateLock)
            state = _activeManagerPtr == managerPointer ? _activeState : null;
        return state?.Ownership.SnapshotPendingMusicBanks()
            ?? new HashSet<string>(StringComparer.Ordinal);
    }

    internal static void Reset()
    {
        ManagerSessionState? previous;
        lock (StateLock)
        {
            previous = _activeState;
            _activeState = null;
            _activeManagerPtr = 0;
        }
        previous?.CancelSessionCts();
    }

    internal static ManagerSessionState GetOrCreateState(nint managerPointer)
    {
        ManagerSessionState? replaced = null;
        ManagerSessionState current;
        lock (StateLock)
        {
            if (_activeState != null && _activeManagerPtr == managerPointer)
                return _activeState;

            replaced = _activeState;
            current = new ManagerSessionState();
            _activeManagerPtr = managerPointer;
            _activeState = current;
        }
        replaced?.CancelSessionCts();
        return current;
    }

    private static async Task LoadSoundtrackWindowedAsync(
        SoundManager manager,
        SoundtrackSO boardSoundtrack
    )
    {
        manager.UnloadSoundTrack();
        if (!IsAlive(manager) || SoundManager._quitting)
            return;

        var entry = GetOrCreateState(manager.Pointer);
        var session = entry.Ownership.BeginSoundtrackSession();
        var token = entry.BeginSessionCts();

        try
        {
            await SoundtrackWindowPolicy.RunSoundtrackLoadAsync(
                entry.Ownership,
                session,
                token,
                new PlaylistAdapter(manager, entry.Ownership, boardSoundtrack)
            );
        }
        catch (OperationCanceledException)
        {
            if (IsAlive(manager) && entry.Ownership.TryClaimPlaylistHandleRelease(session))
                manager.ReleasePlaylistHandle();
        }
        catch (Exception ex)
        {
            BppLog.WarnEvent(SoundtrackLoadFailedEvent, ex, ("reason", "load_exception"));
            if (IsAlive(manager) && entry.Ownership.IsCurrentSession(session))
                manager.PlayingSoundTrackSO = null;
            if (IsAlive(manager) && entry.Ownership.TryClaimPlaylistHandleRelease(session))
                manager.ReleasePlaylistHandle();
        }
    }

    private static async Task MaintainMusicWindowNextFrameAsync(
        SoundManager manager,
        ManagerSessionState entry,
        SoundtrackSO expectedSoundtrack,
        int expectedTrackIndex,
        int session,
        int windowGen,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await AndroidMainThread.Host.FramesAsync(1, cancellationToken);

            if (!IsAlive(manager) || SoundManager._quitting)
                return;

            if (!entry.Ownership.IsCurrentWindow(session, windowGen))
                return;

            if (
                !SameNative(manager.PlayingSoundTrackSO, expectedSoundtrack)
                || (int)manager.TrackIndex != expectedTrackIndex
            )
                return;

            var tracks = ExtractTrackPairs(expectedSoundtrack);
            var loaded = SnapshotLoadedBanks(manager);
            var protectedBanks = CollectManagerProtectedBanks(manager);
            var pending = entry.Ownership.SnapshotPendingMusicBanks();
            var plan = SoundtrackWindowPolicy.PlanMusicWindow(
                tracks,
                expectedTrackIndex,
                loaded,
                protectedBanks,
                pending,
                entry.Ownership.GetPreloadedTrackPair()
            );

            var unloadedCount = 0;
            for (var i = 0; i < plan.InactiveTrackPairsToUnload.Count; i++)
            {
                var pair = plan.InactiveTrackPairsToUnload[i];
                if (
                    manager.IsBankLoaded(pair.MetadataBank, false)
                    && manager.IsBankLoaded(pair.AssetBank, false)
                )
                {
                    manager.UnloadBank(pair.MetadataBank, pair.AssetBank);
                    unloadedCount += 2;
                }
            }

            var banks = manager.Banks;
            for (var i = 0; i < plan.OrphanedMusicBanksToUnload.Count; i++)
            {
                var orphan = plan.OrphanedMusicBanksToUnload[i];
                if (banks != null && banks.ContainsKey(orphan))
                {
                    manager.UnloadRegisteredBank(orphan, banks);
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
                    ("resident_banks", banks?.Count ?? 0)
                );
            }

            var candidates = SoundtrackWindowPolicy.BuildPreloadCandidateOrder(
                tracks,
                expectedTrackIndex,
                SnapshotLoadedBanks(manager)
            );
            if (candidates.Count > 0)
            {
                await PreloadNextTrackAsync(
                    manager,
                    entry,
                    expectedSoundtrack,
                    candidates,
                    session,
                    windowGen,
                    cancellationToken
                );
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            BppLog.WarnEvent(
                SoundtrackLoadFailedEvent,
                ex,
                ("reason", "window_maintenance_failed")
            );
        }
    }

    private static async Task PreloadNextTrackAsync(
        SoundManager manager,
        ManagerSessionState entry,
        SoundtrackSO expectedSoundtrack,
        IReadOnlyList<PreloadCandidate> candidates,
        int session,
        int windowGen,
        CancellationToken cancellationToken
    )
    {
        var clock = Stopwatch.StartNew();
        await AndroidMainThread.Host.WhenAsync(
            () =>
                !IsAlive(manager)
                || SoundManager._quitting
                || !entry.Ownership.IsCurrentWindow(session, windowGen)
                || clock.Elapsed >= NextTrackPreloadDelay,
            Timeout.InfiniteTimeSpan,
            cancellationToken
        );

        if (
            !IsAlive(manager)
            || SoundManager._quitting
            || !entry.Ownership.IsCurrentWindow(session, windowGen)
        )
            return;

        await SoundtrackWindowPolicy.PreloadNextTrackWithFallbackAsync(
            entry.Ownership,
            session,
            windowGen,
            candidates,
            new PreloadAdapter(manager, entry.Ownership, expectedSoundtrack)
        );
    }

    private static void SweepResidualMusicBanks(
        SoundManager manager,
        MusicBankOwnershipState ownership,
        string reason
    )
    {
        var banks = manager.Banks;
        if (banks == null)
            return;

        var protectedBanks = CollectManagerProtectedBanks(manager);
        var loaded = SnapshotLoadedBanks(manager);
        var pending = ownership.SnapshotPendingMusicBanks();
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
            if (banks.ContainsKey(bankName))
            {
                manager.UnloadRegisteredBank(bankName, banks);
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
                ("resident_banks", banks.Count)
            );
        }
    }

    private static void ReconcileMusicPair(
        SoundManager? manager,
        MusicBankOwnershipState ownership,
        BankPair pair
    )
    {
        if (!IsAlive(manager) || SoundManager._quitting)
            return;

        var banks = manager!.Banks;
        if (banks == null)
            return;

        var protectedBanks = CollectManagerProtectedBanks(manager);
        var loaded = SnapshotLoadedBanks(manager);
        var pending = ownership.SnapshotPendingMusicBanks();
        var soundtrack = manager.PlayingSoundTrackSO;
        var keepBanks = SoundtrackWindowPolicy.BuildMusicKeepSet(
            IsAlive(soundtrack) ? ExtractTrackPairs(soundtrack!) : null,
            (int)manager.TrackIndex,
            ownership.GetPreloadedTrackPair()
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
            if (banks.ContainsKey(bankName))
                manager.UnloadRegisteredBank(bankName, banks);
        }
    }

    internal static string[] CollectManagerProtectedBanks(SoundManager manager) =>
        [
            manager.MasterStringsBank ?? string.Empty,
            manager.MasterBank ?? string.Empty,
            manager.MasterAssetBank ?? string.Empty,
            manager.CommonBank ?? string.Empty,
            manager.CommonAssetBank ?? string.Empty,
            manager._boardAudioBank ?? string.Empty,
        ];

    private static List<BankPair> ExtractTrackPairs(SoundtrackSO soundtrack)
    {
        var count = soundtrack.MusicTracks?.Length ?? 0;
        var pairs = new List<BankPair>(count);
        for (uint i = 0; i < count; i++)
        {
            pairs.Add(
                new BankPair(
                    soundtrack.TrackBankName(i, false) ?? string.Empty,
                    soundtrack.TrackBankName(i, true) ?? string.Empty
                )
            );
        }
        return pairs;
    }

    private static List<LoadedBankSnapshot> SnapshotLoadedBanks(SoundManager manager)
    {
        var banks = manager.Banks;
        if (banks == null)
            return [];

        var entries = banks.ToArray();
        var snapshot = new List<LoadedBankSnapshot>(entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Value != null)
                snapshot.Add(new LoadedBankSnapshot(entry.Key, MapBankCategory(entry.Value.Type)));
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
        var banks = manager.Banks;
        if (banks == null)
            return 0;

        var count = 0;
        foreach (var entry in banks.ToArray())
        {
            if (entry.Value?.Type == FModBank.EBankType.Music)
                count++;
        }
        return count;
    }

    private static bool IsAlive(UnityEngine.Object? obj) =>
        obj is { WasCollected: false } && obj != null;

    private static bool SameNative(UnityEngine.Object? a, UnityEngine.Object? b) =>
        IsAlive(a) && IsAlive(b) && a!.Pointer == b!.Pointer;

    internal sealed class ManagerSessionState
    {
        private readonly object _ctsLock = new();
        private CancellationTokenSource? _sessionCts;
        private CancellationToken _sessionToken = CancellationToken.None;

        public MusicBankOwnershipState Ownership { get; } = new();

        public CancellationToken CurrentSessionToken
        {
            get
            {
                lock (_ctsLock)
                    return _sessionToken;
            }
        }

        public CancellationToken BeginSessionCts()
        {
            CancellationTokenSource? previous;
            CancellationToken token;
            lock (_ctsLock)
            {
                previous = _sessionCts;
                var next = new CancellationTokenSource();
                _sessionCts = next;
                token = next.Token;
                _sessionToken = token;
            }
            CancelAndDispose(previous);
            return token;
        }

        public void CancelSessionCts()
        {
            CancellationTokenSource? previous;
            lock (_ctsLock)
            {
                previous = _sessionCts;
                _sessionCts = null;
                _sessionToken = CancellationToken.None;
            }
            CancelAndDispose(previous);
        }

        private static void CancelAndDispose(CancellationTokenSource? cts)
        {
            if (cts == null)
                return;
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException) { }
            finally
            {
                cts.Dispose();
            }
        }
    }

    private abstract class AudioAdapter(
        SoundManager soundManager,
        MusicBankOwnershipState musicOwnership
    ) : ISoundtrackAudioAdapter
    {
        protected SoundManager Manager { get; } = soundManager;
        protected MusicBankOwnershipState Ownership { get; } = musicOwnership;

        // Await the game's LoadBankAsync to completion without early cancellation so
        // EndPendingMusicPair + ReconcileMusicPair run after Banks registration settles.
        public Task<bool> LoadBankPairAsync(BankPair pair) =>
            !IsAlive(Manager) || SoundManager._quitting
                ? Task.FromResult(false)
                : Il2CppTasks.AwaitAsync(
                    Manager.LoadBankAsync(
                        FModBank.EBankType.Music,
                        pair.MetadataBank,
                        pair.AssetBank
                    ),
                    "soundtrack music bank"
                );

        public void ReconcileMusicPair(BankPair pair) =>
            AndroidSoundtrackWindowController.ReconcileMusicPair(Manager, Ownership, pair);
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
            var path = IsAlive(boardSoundtrack) ? boardSoundtrack.SoundtrackPath : null;
            if (string.IsNullOrEmpty(path))
            {
                BppLog.WarnEvent(SoundtrackLoadFailedEvent, ("reason", "empty_soundtrack_path"));
                return null;
            }

            var playlistLoadHandle = Addressables.LoadAssetAsync<SoundtrackSO>(path);
            Manager._playlistLoadHandle = playlistLoadHandle;
            Ownership.RegisterPlaylistHandle(session);

            await AndroidMainThread.Host.WhenAsync(
                () => !IsAlive(Manager) || SoundManager._quitting || playlistLoadHandle.IsDone,
                PlaylistLoadTimeout,
                cancellationToken
            );

            cancellationToken.ThrowIfCancellationRequested();
            if (SoundManager._quitting || !IsAlive(Manager))
                return null;

            if (
                playlistLoadHandle.Status != AsyncOperationStatus.Succeeded
                || !IsAlive(playlistLoadHandle.Result)
            )
            {
                BppLog.WarnEvent(
                    SoundtrackLoadFailedEvent,
                    ("reason", "addressable_load_failed"),
                    ("path", path)
                );
                return null;
            }

            return playlistLoadHandle.Result;
        }

        public void ReleasePlaylistHandle()
        {
            if (IsAlive(Manager))
                Manager.ReleasePlaylistHandle();
        }

        public BankPair? GetInitialTrackPair(SoundtrackSO playlist)
        {
            if (
                !IsAlive(playlist)
                || playlist.MusicTracks == null
                || playlist.MusicTracks.Length == 0
            )
            {
                BppLog.WarnEvent(SoundtrackLoadFailedEvent, ("reason", "empty_playlist"));
                return null;
            }

            return new BankPair(
                playlist.TrackBankName(0u, false) ?? string.Empty,
                playlist.TrackBankName(0u, true) ?? string.Empty
            );
        }

        public void ActivatePlaylist(SoundtrackSO playlist)
        {
            Manager.PlayingSoundTrackSO = playlist;
            Manager.TrackIndex = 0u;
        }

        public void PlayInitialTrack(SoundtrackSO playlist, BankPair pair, long elapsedMs)
        {
            if (SoundManager._quitting || !IsAlive(Manager))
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
                ("resident_banks", Manager.Banks?.Count ?? 0)
            );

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
            IsAlive(Manager)
            && !SoundManager._quitting
            && SameNative(Manager.PlayingSoundTrackSO, expectedSoundtrack);

        public void LogException(Exception exception) =>
            BppLog.WarnEvent(SoundtrackLoadFailedEvent, exception, ("reason", "preload_exception"));

        public void OnPreloaded(PreloadCandidate candidate, long elapsedMs)
        {
            if (!IsAlive(Manager) || SoundManager._quitting)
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
                ("resident_banks", Manager.Banks?.Count ?? 0)
            );
        }
    }
}
