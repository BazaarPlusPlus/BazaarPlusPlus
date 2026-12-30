#nullable enable
using System.Diagnostics;
using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Core.Audio;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2Cpp;
using Il2CppAssets.Scripts.Audio;
using Il2CppTheBazaar;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace BazaarPlusPlus.Android.GameInterop;

internal static class AndroidSoundtrackPatchGate
{
    private static volatile bool _installed;

    internal static bool IsActive => _installed;

    internal static void SetInstalled(bool installed) => _installed = installed;

    internal static void Disable() => _installed = false;
}

internal sealed class AndroidSoundtrackSessionRegistry
{
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _externalProtectedBanks = new(StringComparer.Ordinal);
    private nint _activeManagerPtr;
    private AndroidSoundtrackManagerState? _activeState;

    public AndroidSoundtrackManagerState BeginStateForManager(
        nint managerPointer,
        Action? releaseHandle = null
    )
    {
        AndroidSoundtrackManagerState? replaced = null;
        AndroidSoundtrackManagerState current;
        lock (_lock)
        {
            if (_activeState != null && _activeManagerPtr == managerPointer)
            {
                if (releaseHandle != null)
                    _activeState.AttachReleaseHandle(releaseHandle);
                return _activeState;
            }

            replaced = _activeState;
            current = new AndroidSoundtrackManagerState(releaseHandle);
            _activeManagerPtr = managerPointer;
            _activeState = current;
        }
        if (replaced != null)
        {
            replaced.CancelSessionCts();
            replaced.Ownership.InvalidateSoundtrackSession();
        }
        return current;
    }

    public AndroidSoundtrackManagerState? TryGetState(nint managerPointer)
    {
        lock (_lock)
            return _activeState != null && _activeManagerPtr == managerPointer
                ? _activeState
                : null;
    }

    public AndroidSoundtrackManagerState? TryGetOrAdoptState(
        nint managerPointer,
        Action? releaseHandle = null
    )
    {
        lock (_lock)
        {
            if (_activeState != null)
            {
                if (_activeManagerPtr != managerPointer)
                    return null;
                if (releaseHandle != null)
                    _activeState.AttachReleaseHandle(releaseHandle);
                return _activeState;
            }

            var created = new AndroidSoundtrackManagerState(releaseHandle);
            _activeManagerPtr = managerPointer;
            _activeState = created;
            return created;
        }
    }

    public void ProtectExternalMusicBankPair(string? metadataBank, string? assetBank)
    {
        lock (_lock)
        {
            IncrementExternalLocked(metadataBank);
            if (!string.Equals(assetBank, metadataBank, StringComparison.Ordinal))
                IncrementExternalLocked(assetBank);
        }
    }

    public void ReleaseExternalMusicBankPair(string? metadataBank, string? assetBank)
    {
        lock (_lock)
        {
            DecrementExternalLocked(metadataBank);
            if (!string.Equals(assetBank, metadataBank, StringComparison.Ordinal))
                DecrementExternalLocked(assetBank);
        }
    }

    public HashSet<string> SnapshotExternalProtectedMusicBanks()
    {
        lock (_lock)
            return new HashSet<string>(_externalProtectedBanks.Keys, StringComparer.Ordinal);
    }

    public HashSet<string> SnapshotPendingMusicBanks(nint managerPointer)
    {
        AndroidSoundtrackManagerState? state;
        lock (_lock)
            state = _activeManagerPtr == managerPointer ? _activeState : null;
        return state?.Ownership.SnapshotPendingMusicBanks()
            ?? new HashSet<string>(StringComparer.Ordinal);
    }

    public void Reset(bool canReleaseHandleOnCurrentThread)
    {
        AndroidSoundtrackManagerState? previous;
        lock (_lock)
        {
            previous = _activeState;
            _activeState = null;
            _activeManagerPtr = 0;
            _externalProtectedBanks.Clear();
        }
        if (previous == null)
            return;

        previous.CancelSessionCts();
        previous.Ownership.InvalidateSoundtrackSession();
        if (
            canReleaseHandleOnCurrentThread && previous.Ownership.TryClaimAnyPlaylistHandleRelease()
        )
            previous.TryInvokeReleaseHandle();
    }

    private void IncrementExternalLocked(string? bankName)
    {
        if (string.IsNullOrEmpty(bankName))
            return;
        _externalProtectedBanks.TryGetValue(bankName!, out var count);
        _externalProtectedBanks[bankName!] = count + 1;
    }

    private void DecrementExternalLocked(string? bankName)
    {
        if (string.IsNullOrEmpty(bankName))
            return;
        if (!_externalProtectedBanks.TryGetValue(bankName!, out var count) || count <= 1)
            _externalProtectedBanks.Remove(bankName!);
        else
            _externalProtectedBanks[bankName!] = count - 1;
    }
}

internal sealed class AndroidSoundtrackManagerState
{
    private readonly object _ctsLock = new();
    private Action? _releaseHandle;
    private CancellationTokenSource? _sessionCts;
    private CancellationToken _sessionToken = CancellationToken.None;

    public AndroidSoundtrackManagerState(Action? releaseHandle = null)
    {
        _releaseHandle = releaseHandle;
    }

    public MusicBankOwnershipState Ownership { get; } = new();

    public void AttachReleaseHandle(Action releaseHandle)
    {
        lock (_ctsLock)
            _releaseHandle = releaseHandle;
    }

    public void TryInvokeReleaseHandle()
    {
        Action? release;
        lock (_ctsLock)
            release = _releaseHandle;
        release?.Invoke();
    }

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

    internal static AndroidSoundtrackSessionRegistry Registry { get; } = new();

    internal static void StartLoadSoundtrack(SoundManager? manager, SoundtrackSO? boardSoundtrack)
    {
        if (!AndroidMainThread.Host.IsCurrentThread)
        {
            AndroidMainThread.Host.Post(_ => StartLoadSoundtrack(manager, boardSoundtrack), null);
            return;
        }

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
        if (!AndroidMainThread.Host.IsCurrentThread)
        {
            AndroidMainThread.Host.Post(_ => OnSoundtrackTrackPlayed(manager, trackIndex), null);
            return;
        }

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

        var entry = Registry.TryGetOrAdoptState(manager.Pointer, CreateHandleReleaser(manager));
        if (entry == null)
            return;

        var (session, windowGen) = entry.Ownership.BeginMusicWindow();
        var token = entry.CurrentSessionToken;

        // Defer by 2 pump frames so unloading never runs re-entrantly inside FMOD's
        // EVENT_CALLBACK dispatch even if PlayTrack occurred before this frame's pump tick.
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
        if (!AndroidMainThread.Host.IsCurrentThread)
        {
            AndroidMainThread.Host.Post(_ => OnSoundtrackUnloaded(manager), null);
            return;
        }

        if (!IsAlive(manager))
            return;

        var entry = Registry.TryGetState(manager!.Pointer);
        if (entry == null)
            return;

        entry.CancelSessionCts();
        // UnloadSoundTrack() has already relinquished manager._playlistLoadHandle synchronously.
        entry.Ownership.MarkPlaylistHandleRelinquished();
        entry.Ownership.InvalidateSoundtrackSession();

        if (!SoundManager._quitting)
            SweepResidualMusicBanks(manager, entry.Ownership, "unload_soundtrack");
    }

    internal static void OnMenuAudioStarted(SoundManager? manager)
    {
        if (!AndroidMainThread.Host.IsCurrentThread)
        {
            AndroidMainThread.Host.Post(_ => OnMenuAudioStarted(manager), null);
            return;
        }

        if (!IsAlive(manager) || SoundManager._quitting)
            return;

        var entry = Registry.TryGetState(manager!.Pointer);
        if (entry != null)
        {
            entry.CancelSessionCts();
            entry.Ownership.InvalidateSoundtrackSession();
        }
        manager.CancelSoundtrackLoad();

        if (IsAlive(manager.PlayingSoundTrackSO))
        {
            manager.UnloadSoundTrack();
            return;
        }

        if (entry != null && entry.Ownership.TryClaimAnyPlaylistHandleRelease())
            manager.ReleasePlaylistHandle();

        SweepResidualMusicBanks(manager, entry?.Ownership, "main_menu");
    }

    internal static void ProtectExternalMusicBankPair(string? metadataBank, string? assetBank) =>
        Registry.ProtectExternalMusicBankPair(metadataBank, assetBank);

    internal static void ReleaseExternalMusicBankPair(string? metadataBank, string? assetBank) =>
        Registry.ReleaseExternalMusicBankPair(metadataBank, assetBank);

    internal static HashSet<string> SnapshotExternalProtectedMusicBanks() =>
        Registry.SnapshotExternalProtectedMusicBanks();

    internal static HashSet<string> SnapshotPendingMusicBanks(SoundManager? manager)
    {
        if (!IsAlive(manager))
            return new HashSet<string>(StringComparer.Ordinal);
        return Registry.SnapshotPendingMusicBanks(manager!.Pointer);
    }

    internal static void Reset() => Registry.Reset(AndroidMainThread.Host.IsCurrentThread);

    private static Action CreateHandleReleaser(SoundManager manager)
    {
        var weak = new WeakReference<SoundManager>(manager);
        return () =>
        {
            if (weak.TryGetTarget(out var target) && IsAlive(target))
            {
                try
                {
                    target!.ReleasePlaylistHandle();
                }
                catch (Exception ex)
                {
                    BppLog.WarnEvent(
                        SoundtrackLoadFailedEvent,
                        ex,
                        ("reason", "reset_release_failed")
                    );
                }
            }
        };
    }

    private static async Task LoadSoundtrackWindowedAsync(
        SoundManager manager,
        SoundtrackSO boardSoundtrack
    )
    {
        AndroidSoundtrackManagerState? entry = null;
        var session = 0;
        try
        {
            manager.UnloadSoundTrack();
            if (!IsAlive(manager) || SoundManager._quitting)
                return;

            entry = Registry.BeginStateForManager(manager.Pointer, CreateHandleReleaser(manager));
            session = entry.Ownership.BeginSoundtrackSession();
            var token = entry.BeginSessionCts();

            var started = await SoundtrackWindowPolicy.RunSoundtrackLoadAsync(
                entry.Ownership,
                session,
                token,
                new PlaylistAdapter(manager, entry.Ownership, boardSoundtrack)
            );
            if (!started && IsAlive(manager) && entry.Ownership.IsCurrentSession(session))
            {
                manager.PlayingSoundTrackSO = null;
                if (entry.Ownership.TryClaimPlaylistHandleRelease(session))
                    manager.ReleasePlaylistHandle();
                if (!SoundManager._quitting)
                    SweepResidualMusicBanks(manager, entry.Ownership, "load_failed");
            }
        }
        catch (OperationCanceledException)
        {
            if (
                entry != null
                && IsAlive(manager)
                && entry.Ownership.TryClaimPlaylistHandleRelease(session)
            )
                manager.ReleasePlaylistHandle();
        }
        catch (Exception ex)
        {
            BppLog.WarnEvent(SoundtrackLoadFailedEvent, ex, ("reason", "load_exception"));
            if (entry != null && IsAlive(manager) && entry.Ownership.IsCurrentSession(session))
            {
                manager.PlayingSoundTrackSO = null;
                if (entry.Ownership.TryClaimPlaylistHandleRelease(session))
                    manager.ReleasePlaylistHandle();
                if (!SoundManager._quitting)
                    SweepResidualMusicBanks(manager, entry.Ownership, "load_exception");
            }
            else if (
                entry != null
                && IsAlive(manager)
                && entry.Ownership.TryClaimPlaylistHandleRelease(session)
            )
            {
                manager.ReleasePlaylistHandle();
            }
        }
    }

    private static async Task MaintainMusicWindowNextFrameAsync(
        SoundManager manager,
        AndroidSoundtrackManagerState entry,
        SoundtrackSO expectedSoundtrack,
        int expectedTrackIndex,
        int session,
        int windowGen,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await AndroidMainThread.Host.FramesAsync(2, cancellationToken);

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
        AndroidSoundtrackManagerState entry,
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
        MusicBankOwnershipState? ownership,
        string reason
    )
    {
        var banks = manager.Banks;
        if (banks == null)
            return;

        var protectedBanks = CollectManagerProtectedBanks(manager);
        var loaded = SnapshotLoadedBanks(manager);
        var pending = ownership?.SnapshotPendingMusicBanks();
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

    internal static List<string> CollectManagerProtectedBanks(SoundManager manager)
    {
        var protectedBanks = new List<string>(8)
        {
            manager.MasterStringsBank ?? string.Empty,
            manager.MasterBank ?? string.Empty,
            manager.MasterAssetBank ?? string.Empty,
            manager.CommonBank ?? string.Empty,
            manager.CommonAssetBank ?? string.Empty,
            manager._boardAudioBank ?? string.Empty,
        };
        foreach (var name in Registry.SnapshotExternalProtectedMusicBanks())
            protectedBanks.Add(name);
        return protectedBanks;
    }

    private static bool IsCombatAudioActive(SoundManager manager)
    {
        if (Data.IsInCombat || AndroidReplayMusic.Session.InCombat)
            return true;
        var player = manager.MusicPlayer;
        return player != null && player.MusicEvent.isValid() && player.IsCombatMusic();
    }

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

    private abstract class AudioAdapter(
        SoundManager soundManager,
        MusicBankOwnershipState musicOwnership
    ) : ISoundtrackAudioAdapter
    {
        protected SoundManager Manager { get; } = soundManager;
        protected MusicBankOwnershipState Ownership { get; } = musicOwnership;

        // Wait until the game's LoadBankAsync genuinely settles (no 30s timeout) so background
        // suspension cannot drop pending ownership before Banks registration finishes;
        // AndroidMainThread.Host.Stop() still cancels waits on app shutdown.
        public Task<bool> LoadBankPairAsync(BankPair pair) =>
            !IsAlive(Manager) || SoundManager._quitting
                ? Task.FromResult(false)
                : Il2CppTasks.AwaitAsync(
                    Manager.LoadBankAsync(
                        FModBank.EBankType.Music,
                        pair.MetadataBank,
                        pair.AssetBank
                    ),
                    "soundtrack music bank",
                    timeout: Timeout.InfiniteTimeSpan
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

            var combatActive = IsCombatAudioActive(Manager);
            BppLog.InfoEvent(
                MusicTrackLoadedEvent,
                ("stage", combatActive ? "initial_deferred_combat" : "initial"),
                ("soundtrack", playlist.name),
                ("track_index", 0),
                ("track_count", playlist.MusicTracks.Length),
                ("metadata_bank", pair.MetadataBank),
                ("asset_bank", pair.AssetBank),
                ("elapsed_ms", elapsedMs),
                ("resident_music_banks", CountResidentMusicBanks(Manager)),
                ("resident_banks", Manager.Banks?.Count ?? 0)
            );

            if (!combatActive)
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
