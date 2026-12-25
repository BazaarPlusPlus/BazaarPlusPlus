#pragma warning disable CS0436
#nullable enable
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Assets.Scripts.Audio;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace BazaarPlusPlus.Host.Ios;

/// <summary>
/// Pure policy + runtime coordinator for iOS FMOD bank memory and async-loading optimizations:
/// <list type="bullet">
///   <item>
///     <description>
///       Maintains a 2-track sliding window (active playing track + 1 preloaded next track) for
///       <see cref="SoundManager.LoadSoundtrack"/> / <see cref="SoundManager.PlayTrack"/> instead of
///       preloading and pinning all 8–15 tracks (16–24 MB) every 20 seconds for an entire run.
///     </description>
///   </item>
///   <item>
///     <description>
///       Tracks in-flight music bank pairs per manager so sweeps never tear down a half-loaded pair
///       mid-flight, and reconciles each registered half independently on completion against current
///       ownership, <see cref="BankCategory.Music"/>, pending loads, and protected core banks.
///     </description>
///   </item>
///   <item>
///     <description>
///       Redirects synchronous <c>WaitForCompletion()</c> bank loads in
///       <see cref="SoundBankLoader.Start"/> and <see cref="SoundManager.LoadTutorialVO"/> to
///       <see cref="SoundManager.LoadBankAsync"/> with coalesced claim tracking and lease-only
///       unload guards (and fixes <see cref="SoundManager.UnloadTutorialVO"/> checking
///       <c>isMetadata: true</c>).
///     </description>
///   </item>
///   <item>
///     <description>
///       Tightens <see cref="SoundManager._voBankLru"/> capacity on iOS from 8 to
///       <see cref="IosVoBankCacheCapacity"/> so inactive opponent/encounter VO banks (up to ~6.9 MB
///       each) are evicted instead of accumulating ~40 MB in native FMOD memory.
///     </description>
///   </item>
/// </list>
/// </summary>
internal static class IosFmodBankPolicy
{
    internal const int DesktopVoBankCacheCapacity = 8;
    internal const int IosVoBankCacheCapacity = 3;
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
    private static readonly BppLogEvent AsyncBankLoadEvent = new(
        BppLogFeatureScope.Touch,
        "touch.fmod_bank.async_load"
    );
    private static readonly BppLogEvent TutorialVoUnloadedEvent = new(
        BppLogFeatureScope.Touch,
        "touch.fmod_bank.tutorial_unloaded"
    );
    private static readonly BppLogEvent VoLruTunedEvent = new(
        BppLogFeatureScope.Touch,
        "touch.fmod_bank.vo_lru_tuned"
    );

    private static readonly HashSet<string> BuiltInProtectedBanks = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "Master",
        "Master.strings",
        "Master.assets",
        "Common",
        "Common.assets",
        "Menu",
        "Menu.assets",
        "SFX",
        "SFX.assets",
        "UI",
        "UI.assets",
    };

    private static readonly FieldInfo? VoBankLruField = typeof(SoundManager).GetField(
        "_voBankLru",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );

    private static readonly ConditionalWeakTable<SoundManager, ManagerAudioState> ManagerStates =
        new();
    private static readonly SoundBankLoaderTracker RuntimeSoundBankLoaderTracker = new();

    internal enum BankCategory
    {
        Master,
        Music,
        Sfx,
        Vo,
    }

    internal readonly record struct BankPair(string MetadataBank, string AssetBank)
    {
        internal bool IsValid =>
            !string.IsNullOrEmpty(MetadataBank) && !string.IsNullOrEmpty(AssetBank);
    }

    internal readonly record struct LoadedBankSnapshot(string BankName, BankCategory Category);

    internal readonly record struct PreloadCandidate(int TrackIndex, BankPair Pair);

    internal sealed record MusicWindowPlan(
        int ActiveTrackIndex,
        int? NextTrackIndex,
        ISet<string> KeepBanks,
        IReadOnlyList<BankPair> InactiveTrackPairsToUnload,
        IReadOnlyList<string> OrphanedMusicBanksToUnload,
        BankPair? NextTrackToPreload
    );

    /// <summary>
    /// Tracks soundtrack session/window ownership and per-bank pending music load refcounts for a
    /// single <see cref="SoundManager"/> instance.
    /// </summary>
    internal sealed class MusicBankOwnershipState
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, int> _pendingMusicBankRefs = new(
            StringComparer.Ordinal
        );
        private int _soundtrackSession;
        private int _windowGeneration;
        private int? _playlistHandleOwnerSession;
        private BankPair? _preloadedTrackPair;

        internal int BeginSoundtrackSession()
        {
            lock (_sync)
            {
                _preloadedTrackPair = null;
                _windowGeneration++;
                return ++_soundtrackSession;
            }
        }

        internal void InvalidateSoundtrackSession()
        {
            lock (_sync)
            {
                _preloadedTrackPair = null;
                _soundtrackSession++;
                _windowGeneration++;
            }
        }

        internal void RegisterPlaylistHandle(int session)
        {
            lock (_sync)
            {
                if (_soundtrackSession == session)
                    _playlistHandleOwnerSession = session;
            }
        }

        internal void MarkPlaylistHandleRelinquished()
        {
            lock (_sync)
                _playlistHandleOwnerSession = null;
        }

        internal bool TryClaimPlaylistHandleRelease(int session)
        {
            lock (_sync)
            {
                if (_playlistHandleOwnerSession != session)
                    return false;
                _playlistHandleOwnerSession = null;
                return true;
            }
        }

        internal bool TryClaimAnyPlaylistHandleRelease()
        {
            lock (_sync)
            {
                if (!_playlistHandleOwnerSession.HasValue)
                    return false;
                _playlistHandleOwnerSession = null;
                return true;
            }
        }

        internal (int Session, int WindowGeneration) BeginMusicWindow()
        {
            lock (_sync)
            {
                _preloadedTrackPair = null;
                var windowGen = ++_windowGeneration;
                return (_soundtrackSession, windowGen);
            }
        }

        internal bool IsCurrentSession(int session)
        {
            lock (_sync)
                return _soundtrackSession == session;
        }

        internal bool IsCurrentWindow(int session, int windowGen)
        {
            lock (_sync)
                return _soundtrackSession == session && _windowGeneration == windowGen;
        }

        internal void SetPreloadedTrackPair(int session, int windowGen, BankPair pair)
        {
            lock (_sync)
            {
                if (_soundtrackSession == session && _windowGeneration == windowGen)
                    _preloadedTrackPair = pair;
            }
        }

        internal BankPair? GetPreloadedTrackPair()
        {
            lock (_sync)
                return _preloadedTrackPair;
        }

        internal void BeginPendingMusicPair(BankPair pair)
        {
            lock (_sync)
            {
                IncrementPendingLocked(pair.MetadataBank);
                if (!string.Equals(pair.AssetBank, pair.MetadataBank, StringComparison.Ordinal))
                    IncrementPendingLocked(pair.AssetBank);
            }
        }

        internal void EndPendingMusicPair(BankPair pair)
        {
            lock (_sync)
            {
                DecrementPendingLocked(pair.MetadataBank);
                if (!string.Equals(pair.AssetBank, pair.MetadataBank, StringComparison.Ordinal))
                    DecrementPendingLocked(pair.AssetBank);
            }
        }

        internal HashSet<string> SnapshotPendingMusicBanks()
        {
            lock (_sync)
                return new HashSet<string>(_pendingMusicBankRefs.Keys, StringComparer.Ordinal);
        }

        private void IncrementPendingLocked(string? bankName)
        {
            if (string.IsNullOrEmpty(bankName))
                return;
            _pendingMusicBankRefs.TryGetValue(bankName!, out var count);
            _pendingMusicBankRefs[bankName!] = count + 1;
        }

        private void DecrementPendingLocked(string? bankName)
        {
            if (string.IsNullOrEmpty(bankName))
                return;
            if (!_pendingMusicBankRefs.TryGetValue(bankName!, out var count) || count <= 1)
                _pendingMusicBankRefs.Remove(bankName!);
            else
                _pendingMusicBankRefs[bankName!] = count - 1;
        }
    }

    /// <summary>
    /// Coalesces overlapping <see cref="SoundManager.LoadTutorialVO"/> calls for the same bank pair
    /// and ensures a stale continuation only unloads when no active claim exists for that pair.
    /// </summary>
    internal sealed class TutorialVoCoordinator
    {
        private readonly object _sync = new();
        private readonly Dictionary<BankPair, Task<bool>> _inFlightLoads = new();
        private BankPair? _claimedPair;

        internal BankPair? ClaimedPair
        {
            get
            {
                lock (_sync)
                    return _claimedPair;
            }
        }

        internal bool HasInFlightLoad(BankPair pair)
        {
            lock (_sync)
                return _inFlightLoads.ContainsKey(pair);
        }

        internal Task<bool> RequestLoadAsync(
            BankPair pair,
            Func<BankPair, bool> isAlreadyLoaded,
            Func<BankPair, Task<bool>> loadBankAsync,
            Action<BankPair> reconcileUnload,
            Action<BankPair, long>? onLoaded = null
        )
        {
            if (!pair.IsValid)
                return Task.FromResult(false);

            Task<bool>? existingTask;
            bool alreadyLoaded = false;
            lock (_sync)
            {
                _claimedPair = pair;
                if (_inFlightLoads.TryGetValue(pair, out existingTask))
                    return existingTask;

                if (isAlreadyLoaded(pair))
                    alreadyLoaded = true;
            }

            if (alreadyLoaded)
                return Task.FromResult(true);

            var tcs = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            lock (_sync)
            {
                if (_inFlightLoads.TryGetValue(pair, out existingTask))
                    return existingTask;
                _inFlightLoads[pair] = tcs.Task;
            }

            _ = RunLoadCoreAsync(pair, loadBankAsync, reconcileUnload, onLoaded, tcs);
            return tcs.Task;
        }

        internal void Unload(BankPair pair, Action<BankPair> reconcileUnload)
        {
            if (!pair.IsValid)
                return;

            bool inFlight;
            lock (_sync)
            {
                if (_claimedPair.HasValue && _claimedPair.Value == pair)
                    _claimedPair = null;
                inFlight = _inFlightLoads.ContainsKey(pair);
            }

            // If a load for this pair is currently in flight, let its completion reconcile once
            // LoadBankAsync settles instead of racing mid-pair registration.
            if (!inFlight)
                reconcileUnload(pair);
        }

        private async Task RunLoadCoreAsync(
            BankPair pair,
            Func<BankPair, Task<bool>> loadBankAsync,
            Action<BankPair> reconcileUnload,
            Action<BankPair, long>? onLoaded,
            TaskCompletionSource<bool> completion
        )
        {
            var sw = Stopwatch.StartNew();
            var loaded = false;
            try
            {
                loaded = await loadBankAsync(pair);
                sw.Stop();
            }
            catch (Exception ex)
            {
                sw.Stop();
                AppLogger.LogException(ex);
            }
            finally
            {
                bool stillClaimed;
                lock (_sync)
                {
                    if (
                        _inFlightLoads.TryGetValue(pair, out var activeTask)
                        && ReferenceEquals(activeTask, completion.Task)
                    )
                        _inFlightLoads.Remove(pair);

                    stillClaimed = _claimedPair.HasValue && _claimedPair.Value == pair;
                }

                if (!stillClaimed)
                {
                    // Reconcile even on partial/failed loads in case one half registered before
                    // cancellation or failure.
                    reconcileUnload(pair);
                }
                else if (loaded)
                {
                    onLoaded?.Invoke(pair, sw.ElapsedMilliseconds);
                }

                completion.TrySetResult(loaded && stillClaimed);
            }
        }
    }

    /// <summary>
    /// Tracks per-loader async leases and shared reference counts for
    /// <see cref="SoundBankLoader"/>. A loader destroyed before <c>Start</c> never acquired a lease
    /// and never unloads another loader's bank.
    /// </summary>
    internal sealed class SoundBankLoaderTracker
    {
        private readonly object _refLock = new();
        private readonly Dictionary<BankPair, int> _activeLoaderRefs = new();
        private readonly ConditionalWeakTable<object, LoaderLease> _leases = new();

        private sealed class LoaderLease
        {
            internal readonly object Sync = new();
            internal BankPair Pair;
            internal bool Registered;
            internal bool Loaded;
            internal bool Destroyed;
        }

        internal Task StartAsync(
            object loaderKey,
            BankPair pair,
            Func<BankPair, Task<bool>> loadBankAsync,
            Action<BankPair> unloadBank,
            Action<BankPair, long>? onLoaded = null
        )
        {
            if (loaderKey == null || !pair.IsValid)
                return Task.CompletedTask;

            var lease = _leases.GetOrCreateValue(loaderKey);
            lock (lease.Sync)
            {
                if (lease.Destroyed)
                    return Task.CompletedTask;
                lease.Pair = pair;
                if (!lease.Registered)
                {
                    lease.Registered = true;
                    IncrementRef(pair);
                }
            }

            return LoadCoreAsync(pair, lease, loadBankAsync, unloadBank, onLoaded);
        }

        internal void Stop(object? loaderKey, Action<BankPair> unloadBank)
        {
            if (loaderKey == null)
                return;

            // If this loader never called Start (e.g. destroyed between Awake and Start), it owns
            // no lease and must not unload another active loader's bank.
            if (!_leases.TryGetValue(loaderKey, out var lease))
                return;

            bool shouldUnload;
            BankPair pair;
            lock (lease.Sync)
            {
                if (lease.Destroyed)
                    return;
                lease.Destroyed = true;
                pair = lease.Pair;
                var remaining = lease.Registered ? DecrementRef(pair) : 0;
                lease.Registered = false;
                shouldUnload = lease.Loaded && remaining == 0;
            }

            if (shouldUnload)
                unloadBank(pair);
        }

        private async Task LoadCoreAsync(
            BankPair pair,
            LoaderLease lease,
            Func<BankPair, Task<bool>> loadBankAsync,
            Action<BankPair> unloadBank,
            Action<BankPair, long>? onLoaded
        )
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var loaded = await loadBankAsync(pair);
                sw.Stop();
                if (!loaded)
                    return;

                bool unloadImmediately;
                lock (lease.Sync)
                {
                    if (lease.Destroyed)
                    {
                        unloadImmediately = GetRefCount(pair) == 0;
                    }
                    else
                    {
                        lease.Loaded = true;
                        unloadImmediately = false;
                    }
                }

                if (unloadImmediately)
                {
                    unloadBank(pair);
                    return;
                }

                onLoaded?.Invoke(pair, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                AppLogger.LogException(ex);
            }
        }

        private void IncrementRef(BankPair pair)
        {
            lock (_refLock)
            {
                _activeLoaderRefs.TryGetValue(pair, out var count);
                _activeLoaderRefs[pair] = count + 1;
            }
        }

        private int DecrementRef(BankPair pair)
        {
            lock (_refLock)
            {
                if (!_activeLoaderRefs.TryGetValue(pair, out var count) || count <= 1)
                {
                    _activeLoaderRefs.Remove(pair);
                    return 0;
                }
                _activeLoaderRefs[pair] = count - 1;
                return count - 1;
            }
        }

        private int GetRefCount(BankPair pair)
        {
            lock (_refLock)
                return _activeLoaderRefs.TryGetValue(pair, out var count) ? count : 0;
        }
    }

    private sealed class ManagerAudioState
    {
        internal readonly object Sync = new();
        internal readonly MusicBankOwnershipState MusicOwnership = new();
        internal readonly TutorialVoCoordinator TutorialVo = new();
        internal bool VoLruTuned;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="bankName"/> is a core/master/common/menu/UI/SFX
    /// bank that must never be unloaded by iOS music-window or orphan-sweep optimizations.
    /// </summary>
    internal static bool IsProtectedBank(
        string? bankName,
        IReadOnlyCollection<string>? additionalProtectedBanks = null
    )
    {
        if (string.IsNullOrWhiteSpace(bankName))
            return true;

        var trimmed = bankName!.Trim();
        if (BuiltInProtectedBanks.Contains(trimmed))
            return true;

        if (additionalProtectedBanks != null)
        {
            foreach (var protectedName in additionalProtectedBanks)
            {
                if (
                    !string.IsNullOrWhiteSpace(protectedName)
                    && (
                        string.Equals(bankName, protectedName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(
                            trimmed,
                            protectedName.Trim(),
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                )
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Pure state-machine planner for the 2-track sliding music window.
    /// Keeps the active playing track, the immediate next track (or active fallback preloaded pair),
    /// and any in-flight pending music banks protected from sweeps, selects all other loaded
    /// soundtrack track pairs and orphaned <see cref="BankCategory.Music"/> banks for unloading,
    /// and identifies whether the next track needs async preloading.
    /// </summary>
    internal static MusicWindowPlan PlanMusicWindow(
        IReadOnlyList<BankPair>? soundtrackTracks,
        int activeTrackIndex,
        IReadOnlyList<LoadedBankSnapshot>? loadedBanks,
        IReadOnlyCollection<string>? additionalProtectedBanks = null,
        IReadOnlyCollection<string>? pendingMusicBanks = null,
        BankPair? activePreloadedPair = null
    )
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        var pending = BuildPendingSet(pendingMusicBanks);
        var loadedByName = new Dictionary<string, BankCategory>(StringComparer.Ordinal);
        if (loadedBanks != null)
        {
            for (var i = 0; i < loadedBanks.Count; i++)
            {
                var entry = loadedBanks[i];
                if (!string.IsNullOrEmpty(entry.BankName))
                    loadedByName[entry.BankName] = entry.Category;
            }
        }

        var trackCount = soundtrackTracks?.Count ?? 0;
        if (trackCount <= 0 || activeTrackIndex < 0 || activeTrackIndex >= trackCount)
        {
            var orphansOnly = SelectOrphanedMusicBanks(
                loadedByName,
                keep,
                pending,
                additionalProtectedBanks
            );
            return new MusicWindowPlan(
                ActiveTrackIndex: -1,
                NextTrackIndex: null,
                KeepBanks: keep,
                InactiveTrackPairsToUnload: Array.Empty<BankPair>(),
                OrphanedMusicBanksToUnload: orphansOnly,
                NextTrackToPreload: null
            );
        }

        var activePair = soundtrackTracks![activeTrackIndex];
        AddKeepPair(keep, activePair);
        if (activePreloadedPair.HasValue)
            AddKeepPair(keep, activePreloadedPair.Value);

        int? nextTrackIndex = trackCount > 1 ? (activeTrackIndex + 1) % trackCount : null;
        BankPair? nextTrackToPreload = null;
        if (nextTrackIndex.HasValue)
        {
            var nextPair = soundtrackTracks[nextTrackIndex.Value];
            AddKeepPair(keep, nextPair);
            if (
                nextPair.IsValid
                && (
                    !loadedByName.ContainsKey(nextPair.MetadataBank)
                    || !loadedByName.ContainsKey(nextPair.AssetBank)
                )
            )
            {
                nextTrackToPreload = nextPair;
            }
        }

        var inactivePairs = new List<BankPair>();
        var plannedUnloads = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < trackCount; i++)
        {
            var track = soundtrackTracks[i];
            if (!track.IsValid)
                continue;
            if (keep.Contains(track.MetadataBank) || keep.Contains(track.AssetBank))
                continue;
            if (pending.Contains(track.MetadataBank) || pending.Contains(track.AssetBank))
                continue;
            if (
                IsProtectedBank(track.MetadataBank, additionalProtectedBanks)
                || IsProtectedBank(track.AssetBank, additionalProtectedBanks)
            )
                continue;
            if (
                !loadedByName.TryGetValue(track.MetadataBank, out var metaType)
                || !loadedByName.TryGetValue(track.AssetBank, out var assetType)
            )
                continue;
            if (metaType != BankCategory.Music || assetType != BankCategory.Music)
                continue;
            if (
                plannedUnloads.Contains(track.MetadataBank)
                || plannedUnloads.Contains(track.AssetBank)
            )
                continue;

            plannedUnloads.Add(track.MetadataBank);
            plannedUnloads.Add(track.AssetBank);
            inactivePairs.Add(track);
        }

        var orphans = new List<string>();
        foreach (var entry in loadedByName)
        {
            if (entry.Value != BankCategory.Music)
                continue;
            if (keep.Contains(entry.Key) || plannedUnloads.Contains(entry.Key))
                continue;
            if (pending.Contains(entry.Key))
                continue;
            if (IsProtectedBank(entry.Key, additionalProtectedBanks))
                continue;
            orphans.Add(entry.Key);
        }

        return new MusicWindowPlan(
            ActiveTrackIndex: activeTrackIndex,
            NextTrackIndex: nextTrackIndex,
            KeepBanks: keep,
            InactiveTrackPairsToUnload: inactivePairs,
            OrphanedMusicBanksToUnload: orphans,
            NextTrackToPreload: nextTrackToPreload
        );
    }

    /// <summary>
    /// Builds a bounded, single-traversal list of distinct unloaded candidate tracks after
    /// <paramref name="activeTrackIndex"/> so next-track preloading can fall forward if the
    /// immediate next track fails to load instead of stalling on the current track indefinitely.
    /// Returns an empty list if the immediate next distinct track is already loaded.
    /// </summary>
    internal static IReadOnlyList<PreloadCandidate> BuildPreloadCandidateOrder(
        IReadOnlyList<BankPair>? soundtrackTracks,
        int activeTrackIndex,
        IReadOnlyList<LoadedBankSnapshot>? loadedBanks
    )
    {
        var trackCount = soundtrackTracks?.Count ?? 0;
        if (trackCount <= 1 || activeTrackIndex < 0 || activeTrackIndex >= trackCount)
            return Array.Empty<PreloadCandidate>();

        var loadedNames = new HashSet<string>(StringComparer.Ordinal);
        if (loadedBanks != null)
        {
            for (var i = 0; i < loadedBanks.Count; i++)
            {
                if (!string.IsNullOrEmpty(loadedBanks[i].BankName))
                    loadedNames.Add(loadedBanks[i].BankName);
            }
        }

        var activePair = soundtrackTracks![activeTrackIndex];
        var seenPairs = new HashSet<BankPair>();
        if (activePair.IsValid)
            seenPairs.Add(activePair);

        var candidates = new List<PreloadCandidate>();
        for (var offset = 1; offset < trackCount; offset++)
        {
            var index = (activeTrackIndex + offset) % trackCount;
            var pair = soundtrackTracks[index];
            if (!pair.IsValid)
                continue;

            // If the immediate next slot shares the active track's already-loaded bank (e.g.
            // repeated track entries in Music_Soundtrack_Ice_SO), no preload is required for the
            // upcoming transition.
            if (offset == 1 && activePair.IsValid && pair == activePair)
                return Array.Empty<PreloadCandidate>();

            if (!seenPairs.Add(pair))
                continue;

            // If this next track is already loaded in both halves, NextLoadedTrack will advance
            // to it immediately; no preload is needed.
            if (loadedNames.Contains(pair.MetadataBank) && loadedNames.Contains(pair.AssetBank))
            {
                if (candidates.Count == 0)
                    return Array.Empty<PreloadCandidate>();
                continue;
            }

            candidates.Add(new PreloadCandidate(index, pair));
        }

        return candidates;
    }

    /// <summary>
    /// Selects every currently loaded <see cref="BankCategory.Music"/> bank that is safe to sweep
    /// when no soundtrack is active (e.g., after <see cref="SoundManager.UnloadSoundTrack"/> or
    /// on returning to Main Menu), excluding any bank currently in-flight or protected.
    /// </summary>
    internal static IReadOnlyList<string> SelectMusicBanksForFullSweep(
        IReadOnlyList<LoadedBankSnapshot>? loadedBanks,
        IReadOnlyCollection<string>? additionalProtectedBanks = null,
        IReadOnlyCollection<string>? pendingMusicBanks = null
    )
    {
        if (loadedBanks == null || loadedBanks.Count == 0)
            return Array.Empty<string>();

        var pending = BuildPendingSet(pendingMusicBanks);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < loadedBanks.Count; i++)
        {
            var entry = loadedBanks[i];
            if (entry.Category != BankCategory.Music)
                continue;
            if (string.IsNullOrEmpty(entry.BankName) || !seen.Add(entry.BankName))
                continue;
            if (pending.Contains(entry.BankName))
                continue;
            if (IsProtectedBank(entry.BankName, additionalProtectedBanks))
                continue;
            result.Add(entry.BankName);
        }

        return result;
    }

    /// <summary>
    /// Reconciles each half of a completed/stale music <paramref name="pair"/> independently
    /// against current ownership (<paramref name="activeKeepBanks"/>), still-pending loads
    /// (<paramref name="pendingMusicBanks"/>), <see cref="BankCategory.Music"/>, and protected
    /// core banks. Prevents half-loaded bank leaks when cancellation or sweep interleaves between
    /// asset and metadata bank registration.
    /// </summary>
    internal static IReadOnlyList<string> SelectHalfBanksToUnloadOnReconcile(
        BankPair pair,
        IReadOnlyList<LoadedBankSnapshot>? loadedBanks,
        ISet<string>? activeKeepBanks = null,
        IReadOnlyCollection<string>? pendingMusicBanks = null,
        IReadOnlyCollection<string>? additionalProtectedBanks = null
    )
    {
        if (loadedBanks == null || loadedBanks.Count == 0)
            return Array.Empty<string>();

        var pending = BuildPendingSet(pendingMusicBanks);
        var loadedByName = new Dictionary<string, BankCategory>(StringComparer.Ordinal);
        for (var i = 0; i < loadedBanks.Count; i++)
        {
            var entry = loadedBanks[i];
            if (!string.IsNullOrEmpty(entry.BankName))
                loadedByName[entry.BankName] = entry.Category;
        }

        var toUnload = new List<string>(2);
        TryCollectReconcileHalf(
            pair.MetadataBank,
            loadedByName,
            activeKeepBanks,
            pending,
            additionalProtectedBanks,
            toUnload
        );
        if (!string.Equals(pair.AssetBank, pair.MetadataBank, StringComparison.Ordinal))
        {
            TryCollectReconcileHalf(
                pair.AssetBank,
                loadedByName,
                activeKeepBanks,
                pending,
                additionalProtectedBanks,
                toUnload
            );
        }

        return toUnload;
    }

    /// <summary>
    /// Bounded, single-traversal async next-track preloader shared between runtime and unit tests.
    /// On preload failure, falls forward through subsequent distinct tracks while the window stays
    /// valid, tracking pending pairs across sweeps and reconciling stale/failed halves independently.
    /// </summary>
    internal static async Task<PreloadCandidate?> PreloadNextTrackWithFallbackCoreAsync(
        MusicBankOwnershipState ownership,
        int session,
        int windowGen,
        IReadOnlyList<PreloadCandidate> candidates,
        Func<bool> isWindowStillValid,
        Func<BankPair, Task<bool>> loadBankPairAsync,
        Action<BankPair> reconcileStaleOrFailedPair,
        Action<PreloadCandidate, long>? onPreloaded = null
    )
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            if (!ownership.IsCurrentWindow(session, windowGen) || !isWindowStillValid())
                return null;

            var candidate = candidates[i];
            var pair = candidate.Pair;
            if (!pair.IsValid)
                continue;

            var sw = Stopwatch.StartNew();
            var loaded = false;
            var cancelled = false;
            ownership.BeginPendingMusicPair(pair);
            try
            {
                loaded = await loadBankPairAsync(pair);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (ObjectDisposedException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                AppLogger.LogException(ex);
                loaded = false;
            }
            finally
            {
                sw.Stop();
                ownership.EndPendingMusicPair(pair);
            }

            if (
                cancelled
                || !ownership.IsCurrentWindow(session, windowGen)
                || !isWindowStillValid()
            )
            {
                reconcileStaleOrFailedPair(pair);
                return null;
            }

            if (loaded)
            {
                ownership.SetPreloadedTrackPair(session, windowGen, pair);
                onPreloaded?.Invoke(candidate, sw.ElapsedMilliseconds);
                return candidate;
            }

            // Failed attempt: reconcile any half that may have registered before failing, then try
            // the next distinct candidate in the bounded traversal.
            reconcileStaleOrFailedPair(pair);
        }

        return null;
    }

    /// <summary>
    /// Testable soundtrack-load lifecycle runner enforcing session/cancellation invalidation
    /// (including menu entry during a pending playlist load) and per-half pending music bank
    /// reconciliation on cancellation or supersession.
    /// </summary>
    internal static async Task<bool> RunSoundtrackLoadCoreAsync<TPlaylist>(
        MusicBankOwnershipState ownership,
        int session,
        CancellationToken cancellationToken,
        Func<Task<TPlaylist?>> loadPlaylistAsync,
        Action releasePlaylistHandle,
        Func<TPlaylist, BankPair?> getInitialTrackPair,
        Action<TPlaylist> activatePlaylist,
        Func<BankPair, Task<bool>> loadInitialBankPairAsync,
        Action<BankPair> reconcileStalePair,
        Action<TPlaylist, BankPair, long> playInitialTrack
    )
        where TPlaylist : class
    {
        void ReleaseOwnedPlaylistHandle()
        {
            if (ownership.TryClaimPlaylistHandleRelease(session))
                releasePlaylistHandle();
        }

        var sw = Stopwatch.StartNew();
        TPlaylist? playlist;
        try
        {
            playlist = await loadPlaylistAsync();
        }
        catch (OperationCanceledException)
        {
            ReleaseOwnedPlaylistHandle();
            return false;
        }

        if (
            cancellationToken.IsCancellationRequested
            || !ownership.IsCurrentSession(session)
            || playlist == null
        )
        {
            ReleaseOwnedPlaylistHandle();
            return false;
        }

        var initialPair = getInitialTrackPair(playlist);
        if (!initialPair.HasValue || !initialPair.Value.IsValid)
        {
            ReleaseOwnedPlaylistHandle();
            return false;
        }

        activatePlaylist(playlist);

        var pair = initialPair.Value;
        var loaded = false;
        var cancelled = false;
        Exception? loadError = null;
        ownership.BeginPendingMusicPair(pair);
        try
        {
            loaded = await loadInitialBankPairAsync(pair);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            loadError = ex;
        }
        finally
        {
            sw.Stop();
            ownership.EndPendingMusicPair(pair);
        }

        if (loadError != null)
        {
            reconcileStalePair(pair);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(loadError).Throw();
        }

        if (
            cancelled
            || cancellationToken.IsCancellationRequested
            || !ownership.IsCurrentSession(session)
        )
        {
            reconcileStalePair(pair);
            return false;
        }

        if (!loaded)
        {
            reconcileStalePair(pair);
            return false;
        }

        playInitialTrack(playlist, pair, sw.ElapsedMilliseconds);
        return true;
    }

    internal static void TuneVoBankLru(SoundManager? manager)
    {
        if (manager == null || VoBankLruField == null)
            return;

        var state = ManagerStates.GetOrCreateValue(manager);
        lock (state.Sync)
        {
            if (state.VoLruTuned)
                return;
            state.VoLruTuned = true;
        }

        try
        {
            if (VoBankLruField.GetValue(manager) is VOBankLru existing && existing.Count > 0)
                return;

            VoBankLruField.SetValue(manager, new VOBankLru(IosVoBankCacheCapacity));
            BppLog.InfoEvent(
                VoLruTunedEvent,
                ("previous_capacity", DesktopVoBankCacheCapacity),
                ("ios_capacity", IosVoBankCacheCapacity)
            );
        }
        catch (Exception ex)
        {
            BppLog.WarnEvent(VoLruTunedEvent, ex, ("stage", "tune_vo_lru"));
        }
    }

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
        var (session, windowGen) = state.MusicOwnership.BeginMusicWindow();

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
        state.MusicOwnership.MarkPlaylistHandleRelinquished();
        state.MusicOwnership.InvalidateSoundtrackSession();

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
        state.MusicOwnership.InvalidateSoundtrackSession();
        manager.CancelSoundtrackLoad();

        if (manager.PlayingSoundTrackSO != null)
        {
            manager.UnloadSoundTrack();
            return;
        }

        if (state.MusicOwnership.TryClaimAnyPlaylistHandleRelease())
            manager.ReleasePlaylistHandle();

        SweepResidualMusicBanks(manager, state, "main_menu");
    }

    internal static void StartLoadTutorialVoAsync(SoundManager? manager)
    {
        if (manager == null || SoundManager._quitting)
            return;

        var meta = manager.TutorialBank;
        var asset = manager.TutorialAssetBank;
        var pair = new BankPair(meta ?? string.Empty, asset ?? string.Empty);
        if (!pair.IsValid)
            return;

        var state = ManagerStates.GetOrCreateValue(manager);
        _ = state.TutorialVo.RequestLoadAsync(
            pair,
            p =>
                manager != null
                && !SoundManager._quitting
                && manager.IsBankLoaded(p.MetadataBank, isMetadata: false)
                && manager.IsBankLoaded(p.AssetBank, isMetadata: false),
            p =>
                manager == null || SoundManager._quitting
                    ? Task.FromResult(false)
                    : manager.LoadBankAsync(FModBank.EBankType.SFX, p.MetadataBank, p.AssetBank),
            p => ReconcileUnloadTutorialPair(manager, p, logUnload: false),
            (p, elapsedMs) =>
            {
                if (manager != null && !SoundManager._quitting)
                {
                    BppLog.InfoEvent(
                        AsyncBankLoadEvent,
                        ("source", "tutorial_vo"),
                        ("metadata_bank", p.MetadataBank),
                        ("asset_bank", p.AssetBank),
                        ("elapsed_ms", elapsedMs),
                        ("resident_banks", manager.Banks.Count)
                    );
                }
            }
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

        var state = ManagerStates.GetOrCreateValue(manager);
        state.TutorialVo.Unload(
            pair,
            p => ReconcileUnloadTutorialPair(manager, p, logUnload: true)
        );
    }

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

        _ = RuntimeSoundBankLoaderTracker.StartAsync(
            loader,
            pair,
            p =>
                manager == null || SoundManager._quitting
                    ? Task.FromResult(false)
                    : manager.LoadBankAsync(FModBank.EBankType.SFX, p.MetadataBank, p.AssetBank),
            p => UnloadLoaderPairIfUnprotected(manager, p),
            (p, elapsedMs) =>
            {
                if (manager != null && !SoundManager._quitting)
                {
                    BppLog.InfoEvent(
                        AsyncBankLoadEvent,
                        ("source", "sound_bank_loader"),
                        ("metadata_bank", p.MetadataBank),
                        ("asset_bank", p.AssetBank),
                        ("elapsed_ms", elapsedMs),
                        ("resident_banks", manager.Banks.Count)
                    );
                }
            }
        );
    }

    internal static void StopSoundBankLoader(SoundBankLoader? loader)
    {
        if (loader == null)
            return;

        var manager = loader._soundManager;
        RuntimeSoundBankLoaderTracker.Stop(loader, p => UnloadLoaderPairIfUnprotected(manager, p));
    }

    private static async Task LoadSoundtrackWindowedAsync(
        SoundManager manager,
        SoundtrackSO boardSoundtrack
    )
    {
        manager.UnloadSoundTrack();
        var state = ManagerStates.GetOrCreateValue(manager);
        var session = state.MusicOwnership.BeginSoundtrackSession();

        var loadCts = new CancellationTokenSource();
        manager._soundtrackLoadCts = loadCts;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            loadCts.Token,
            manager.destroyCancellationToken
        );

        try
        {
            await RunSoundtrackLoadCoreAsync(
                state.MusicOwnership,
                session,
                linkedCts.Token,
                loadPlaylistAsync: async () =>
                {
                    var playlistLoadHandle = Addressables.LoadAssetAsync<SoundtrackSO>(
                        boardSoundtrack.SoundtrackPath
                    );
                    manager._playlistLoadHandle = playlistLoadHandle;
                    state.MusicOwnership.RegisterPlaylistHandle(session);
                    await playlistLoadHandle.Task;
                    linkedCts.Token.ThrowIfCancellationRequested();
                    if (SoundManager._quitting || manager == null)
                        return null;
                    if (
                        playlistLoadHandle.Status != AsyncOperationStatus.Succeeded
                        || playlistLoadHandle.Result == null
                    )
                    {
                        AppLogger.LogError(
                            "Failed to load SoundTrackSO at path "
                                + boardSoundtrack.SoundtrackPath
                                + ".",
                            preciseTime: true
                        );
                        return null;
                    }
                    return playlistLoadHandle.Result;
                },
                releasePlaylistHandle: () =>
                {
                    if (manager != null)
                        manager.ReleasePlaylistHandle();
                },
                getInitialTrackPair: playlist =>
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
                },
                activatePlaylist: playlist =>
                {
                    manager.PlayingSoundTrackSO = playlist;
                    manager.TrackIndex = 0u;
                },
                loadInitialBankPairAsync: pair =>
                    manager == null || SoundManager._quitting
                        ? Task.FromResult(false)
                        : manager.LoadBankAsync(
                            FModBank.EBankType.Music,
                            pair.MetadataBank,
                            pair.AssetBank
                        ),
                reconcileStalePair: pair => ReconcileMusicPair(manager, state, pair),
                playInitialTrack: (playlist, pair, elapsedMs) =>
                {
                    if (SoundManager._quitting || manager == null)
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
                        ("resident_music_banks", CountResidentMusicBanks(manager)),
                        ("resident_banks", manager.Banks.Count)
                    );

                    // PlayTrack triggers our PlayTrack postfix, which maintains the 2-track sliding
                    // window (unloads inactive music banks and preloads the next track).
                    manager.PlayTrack(0u);
                }
            );
        }
        catch (OperationCanceledException)
        {
            if (manager != null && state.MusicOwnership.TryClaimPlaylistHandleRelease(session))
                manager.ReleasePlaylistHandle();
        }
        catch (Exception ex)
        {
            AppLogger.LogException(ex);
            if (manager != null && state.MusicOwnership.IsCurrentSession(session))
                manager.PlayingSoundTrackSO = null;
            if (manager != null && state.MusicOwnership.TryClaimPlaylistHandleRelease(session))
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
        if (!state.MusicOwnership.IsCurrentWindow(session, windowGen))
            yield break;

        if (
            !ReferenceEquals(manager.PlayingSoundTrackSO, expectedSoundtrack)
            || (int)manager.TrackIndex != expectedTrackIndex
        )
            yield break;

        var tracks = ExtractTrackPairs(expectedSoundtrack);
        var loaded = SnapshotLoadedBanks(manager);
        var protectedBanks = CollectManagerProtectedBanks(manager);
        var pending = state.MusicOwnership.SnapshotPendingMusicBanks();
        var plan = PlanMusicWindow(
            tracks,
            expectedTrackIndex,
            loaded,
            protectedBanks,
            pending,
            state.MusicOwnership.GetPreloadedTrackPair()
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

        var candidates = BuildPreloadCandidateOrder(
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
        ManagerAudioState state,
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

            await PreloadNextTrackWithFallbackCoreAsync(
                state.MusicOwnership,
                session,
                windowGen,
                candidates,
                isWindowStillValid: () =>
                    manager != null
                    && !SoundManager._quitting
                    && ReferenceEquals(manager.PlayingSoundTrackSO, expectedSoundtrack),
                loadBankPairAsync: pair =>
                    manager == null || SoundManager._quitting
                        ? Task.FromResult(false)
                        : manager.LoadBankAsync(
                            FModBank.EBankType.Music,
                            pair.MetadataBank,
                            pair.AssetBank
                        ),
                reconcileStaleOrFailedPair: pair => ReconcileMusicPair(manager, state, pair),
                onPreloaded: (candidate, elapsedMs) =>
                {
                    if (manager == null || SoundManager._quitting)
                        return;
                    BppLog.InfoEvent(
                        MusicTrackLoadedEvent,
                        ("stage", "preload_next"),
                        ("soundtrack", expectedSoundtrack.name),
                        ("track_index", candidate.TrackIndex),
                        ("metadata_bank", candidate.Pair.MetadataBank),
                        ("asset_bank", candidate.Pair.AssetBank),
                        ("elapsed_ms", elapsedMs),
                        ("resident_music_banks", CountResidentMusicBanks(manager)),
                        ("resident_banks", manager.Banks.Count)
                    );
                }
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
        ManagerAudioState state,
        string reason
    )
    {
        var protectedBanks = CollectManagerProtectedBanks(manager);
        var loaded = SnapshotLoadedBanks(manager);
        var pending = state.MusicOwnership.SnapshotPendingMusicBanks();
        var toUnload = SelectMusicBanksForFullSweep(loaded, protectedBanks, pending);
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
        ManagerAudioState state,
        BankPair pair
    )
    {
        if (manager == null || SoundManager._quitting)
            return;

        var protectedBanks = CollectManagerProtectedBanks(manager);
        var loaded = SnapshotLoadedBanks(manager);
        var pending = state.MusicOwnership.SnapshotPendingMusicBanks();
        var keepBanks = BuildCurrentMusicKeepSet(manager, state);
        var toUnload = SelectHalfBanksToUnloadOnReconcile(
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

    private static HashSet<string> BuildCurrentMusicKeepSet(
        SoundManager manager,
        ManagerAudioState state
    )
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        var currentSoundtrack = manager.PlayingSoundTrackSO;
        if (currentSoundtrack == null || currentSoundtrack.MusicTracks == null)
            return keep;

        var tracks = ExtractTrackPairs(currentSoundtrack);
        var activeIndex = (int)manager.TrackIndex;
        if (activeIndex < 0 || activeIndex >= tracks.Count)
            return keep;

        AddKeepPair(keep, tracks[activeIndex]);
        if (tracks.Count > 1)
            AddKeepPair(keep, tracks[(activeIndex + 1) % tracks.Count]);

        var preloaded = state.MusicOwnership.GetPreloadedTrackPair();
        if (preloaded.HasValue)
            AddKeepPair(keep, preloaded.Value);

        return keep;
    }

    private static void ReconcileUnloadTutorialPair(
        SoundManager? manager,
        BankPair pair,
        bool logUnload
    )
    {
        if (manager == null || SoundManager._quitting || !pair.IsValid)
            return;

        var protectedBanks = CollectManagerProtectedBanks(manager);
        if (
            IsProtectedBank(pair.MetadataBank, protectedBanks)
            || IsProtectedBank(pair.AssetBank, protectedBanks)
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

    private static void UnloadLoaderPairIfUnprotected(SoundManager? manager, BankPair pair)
    {
        if (manager == null || SoundManager._quitting || !pair.IsValid)
            return;

        var protectedBanks = CollectManagerProtectedBanks(manager);
        if (
            IsProtectedBank(pair.MetadataBank, protectedBanks)
            || IsProtectedBank(pair.AssetBank, protectedBanks)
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

    private static void TryCollectReconcileHalf(
        string? bankName,
        Dictionary<string, BankCategory> loadedByName,
        ISet<string>? activeKeepBanks,
        HashSet<string> pending,
        IReadOnlyCollection<string>? additionalProtectedBanks,
        List<string> results
    )
    {
        if (string.IsNullOrEmpty(bankName))
            return;
        if (
            !loadedByName.TryGetValue(bankName!, out var category)
            || category != BankCategory.Music
        )
            return;
        if (activeKeepBanks != null && activeKeepBanks.Contains(bankName!))
            return;
        if (pending.Contains(bankName!))
            return;
        if (IsProtectedBank(bankName, additionalProtectedBanks))
            return;
        results.Add(bankName!);
    }

    private static HashSet<string> BuildPendingSet(IReadOnlyCollection<string>? pendingMusicBanks)
    {
        if (pendingMusicBanks == null || pendingMusicBanks.Count == 0)
            return new HashSet<string>(StringComparer.Ordinal);
        return new HashSet<string>(pendingMusicBanks, StringComparer.Ordinal);
    }

    private static List<string> SelectOrphanedMusicBanks(
        Dictionary<string, BankCategory> loadedByName,
        HashSet<string> keep,
        HashSet<string> pending,
        IReadOnlyCollection<string>? additionalProtectedBanks
    )
    {
        var orphans = new List<string>();
        foreach (var entry in loadedByName)
        {
            if (entry.Value != BankCategory.Music)
                continue;
            if (keep.Contains(entry.Key) || pending.Contains(entry.Key))
                continue;
            if (IsProtectedBank(entry.Key, additionalProtectedBanks))
                continue;
            orphans.Add(entry.Key);
        }
        return orphans;
    }

    private static void AddKeepPair(HashSet<string> keep, BankPair pair)
    {
        if (!string.IsNullOrEmpty(pair.MetadataBank))
            keep.Add(pair.MetadataBank);
        if (!string.IsNullOrEmpty(pair.AssetBank))
            keep.Add(pair.AssetBank);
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

    private static string[] CollectManagerProtectedBanks(SoundManager manager) =>
        [
            manager.MasterStringsBank ?? string.Empty,
            manager.MasterBank ?? string.Empty,
            manager.MasterAssetBank ?? string.Empty,
            manager.CommonBank ?? string.Empty,
            manager.CommonAssetBank ?? string.Empty,
        ];
}
