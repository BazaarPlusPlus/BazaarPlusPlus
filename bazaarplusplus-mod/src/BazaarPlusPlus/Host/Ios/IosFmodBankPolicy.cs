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
///       Sweeps inactive/orphaned <see cref="FModBank.EBankType.Music"/> banks on track transition,
///       soundtrack unload, and return to Main Menu, while strictly protecting Master/Common/Menu/SFX/VO
///       and active-window banks.
///     </description>
///   </item>
///   <item>
///     <description>
///       Redirects synchronous <c>WaitForCompletion()</c> bank loads in
///       <see cref="SoundBankLoader.Start"/> and <see cref="SoundManager.LoadTutorialVO"/> to
///       <see cref="SoundManager.LoadBankAsync"/> with lifecycle-safe unload guards (and fixes
///       <see cref="SoundManager.UnloadTutorialVO"/> checking <c>isMetadata: true</c>).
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
    private static readonly ConditionalWeakTable<SoundBankLoader, LoaderLease> LoaderLeases = new();

    private static readonly object LoaderRefLock = new();
    private static readonly Dictionary<BankPair, int> ActiveLoaderRefs = new();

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

    internal sealed record MusicWindowPlan(
        int ActiveTrackIndex,
        int? NextTrackIndex,
        ISet<string> KeepBanks,
        IReadOnlyList<BankPair> InactiveTrackPairsToUnload,
        IReadOnlyList<string> OrphanedMusicBanksToUnload,
        BankPair? NextTrackToPreload
    );

    private sealed class ManagerAudioState
    {
        internal readonly object Sync = new();
        internal int SoundtrackSession;
        internal int WindowGeneration;
        internal int TutorialVoGeneration;
        internal bool TutorialVoClaimed;
        internal bool VoLruTuned;
    }

    private sealed class LoaderLease
    {
        internal readonly object Sync = new();
        internal BankPair Pair;
        internal bool Registered;
        internal bool Loaded;
        internal bool Destroyed;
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
    /// Keeps the active playing track and the immediate next track loaded, selects all other
    /// loaded soundtrack track pairs and orphaned <see cref="FModBank.EBankType.Music"/> banks for
    /// unloading, and identifies whether the next track needs async preloading.
    /// </summary>
    internal static MusicWindowPlan PlanMusicWindow(
        IReadOnlyList<BankPair>? soundtrackTracks,
        int activeTrackIndex,
        IReadOnlyList<LoadedBankSnapshot>? loadedBanks,
        IReadOnlyCollection<string>? additionalProtectedBanks = null
    )
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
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
    /// Selects every currently loaded <see cref="FModBank.EBankType.Music"/> bank that is safe to
    /// sweep when no soundtrack is active (e.g., after <see cref="SoundManager.UnloadSoundTrack"/>
    /// or on returning to Main Menu).
    /// </summary>
    internal static IReadOnlyList<string> SelectMusicBanksForFullSweep(
        IReadOnlyList<LoadedBankSnapshot>? loadedBanks,
        IReadOnlyCollection<string>? additionalProtectedBanks = null
    )
    {
        if (loadedBanks == null || loadedBanks.Count == 0)
            return Array.Empty<string>();

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < loadedBanks.Count; i++)
        {
            var entry = loadedBanks[i];
            if (entry.Category != BankCategory.Music)
                continue;
            if (string.IsNullOrEmpty(entry.BankName) || !seen.Add(entry.BankName))
                continue;
            if (IsProtectedBank(entry.BankName, additionalProtectedBanks))
                continue;
            result.Add(entry.BankName);
        }

        return result;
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
        int session;
        int windowGen;
        lock (state.Sync)
        {
            session = state.SoundtrackSession;
            windowGen = ++state.WindowGeneration;
        }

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
        lock (state.Sync)
        {
            state.SoundtrackSession++;
            state.WindowGeneration++;
        }

        if (!SoundManager._quitting)
            SweepResidualMusicBanks(manager, "unload_soundtrack");
    }

    internal static void OnMenuAudioStarted(SoundManager? manager)
    {
        if (manager == null || SoundManager._quitting)
            return;

        if (manager.PlayingSoundTrackSO != null)
            return;

        SweepResidualMusicBanks(manager, "main_menu");
    }

    internal static void StartLoadTutorialVoAsync(SoundManager? manager)
    {
        if (manager == null || SoundManager._quitting)
            return;

        var meta = manager.TutorialBank;
        var asset = manager.TutorialAssetBank;
        if (string.IsNullOrEmpty(meta) || string.IsNullOrEmpty(asset))
            return;

        var state = ManagerStates.GetOrCreateValue(manager);
        int generation;
        lock (state.Sync)
        {
            state.TutorialVoClaimed = true;
            generation = ++state.TutorialVoGeneration;
        }

        if (
            manager.IsBankLoaded(meta, isMetadata: false)
            && manager.IsBankLoaded(asset, isMetadata: false)
        )
            return;

        _ = LoadTutorialVoCoreAsync(manager, meta, asset, generation);
    }

    internal static void UnloadTutorialVo(SoundManager? manager)
    {
        if (manager == null || SoundManager._quitting)
            return;

        var state = ManagerStates.GetOrCreateValue(manager);
        lock (state.Sync)
        {
            state.TutorialVoClaimed = false;
            state.TutorialVoGeneration++;
        }

        var meta = manager.TutorialBank;
        var asset = manager.TutorialAssetBank;
        if (string.IsNullOrEmpty(meta) || string.IsNullOrEmpty(asset))
            return;

        var protectedBanks = CollectManagerProtectedBanks(manager);
        if (IsProtectedBank(meta, protectedBanks) || IsProtectedBank(asset, protectedBanks))
            return;

        if (
            manager.IsBankLoaded(meta, isMetadata: false)
            && manager.IsBankLoaded(asset, isMetadata: false)
        )
        {
            manager.UnloadBank(meta, asset);
            BppLog.InfoEvent(
                TutorialVoUnloadedEvent,
                ("metadata_bank", meta),
                ("asset_bank", asset),
                ("resident_banks", manager.Banks.Count)
            );
        }
    }

    internal static void StartSoundBankLoaderAsync(SoundBankLoader? loader)
    {
        if (loader == null || SoundManager._quitting)
            return;

        var manager = loader._soundManager;
        var meta = loader.metadataBankName;
        var asset = loader.assetBankName;
        if (manager == null || string.IsNullOrEmpty(meta) || string.IsNullOrEmpty(asset))
            return;

        var pair = new BankPair(meta, asset);
        var lease = LoaderLeases.GetOrCreateValue(loader);
        lock (lease.Sync)
        {
            if (lease.Destroyed)
                return;
            lease.Pair = pair;
            if (!lease.Registered)
            {
                lease.Registered = true;
                IncrementLoaderRef(pair);
            }
        }

        _ = LoadSoundBankLoaderCoreAsync(loader, manager, pair, lease);
    }

    internal static void StopSoundBankLoader(SoundBankLoader? loader)
    {
        if (loader == null)
            return;

        var manager = loader._soundManager;
        if (!LoaderLeases.TryGetValue(loader, out var lease))
        {
            var meta = loader.metadataBankName;
            var asset = loader.assetBankName;
            if (
                manager != null
                && !SoundManager._quitting
                && !string.IsNullOrEmpty(meta)
                && !string.IsNullOrEmpty(asset)
                && !IsProtectedBank(meta, CollectManagerProtectedBanks(manager))
                && !IsProtectedBank(asset, CollectManagerProtectedBanks(manager))
            )
            {
                manager.UnloadBank(meta, asset);
            }
            return;
        }

        bool shouldUnload;
        BankPair pair;
        lock (lease.Sync)
        {
            if (lease.Destroyed)
                return;
            lease.Destroyed = true;
            pair = lease.Pair;
            var remaining = lease.Registered ? DecrementLoaderRef(pair) : 0;
            lease.Registered = false;
            shouldUnload = lease.Loaded && remaining == 0;
        }

        if (shouldUnload && manager != null && !SoundManager._quitting)
        {
            var protectedBanks = CollectManagerProtectedBanks(manager);
            if (
                !IsProtectedBank(pair.MetadataBank, protectedBanks)
                && !IsProtectedBank(pair.AssetBank, protectedBanks)
            )
            {
                manager.UnloadBank(pair.MetadataBank, pair.AssetBank);
            }
        }
    }

    private static async Task LoadSoundtrackWindowedAsync(
        SoundManager manager,
        SoundtrackSO boardSoundtrack
    )
    {
        manager.UnloadSoundTrack();
        var state = ManagerStates.GetOrCreateValue(manager);
        int session;
        lock (state.Sync)
        {
            session = ++state.SoundtrackSession;
            state.WindowGeneration++;
        }

        var loadCts = new CancellationTokenSource();
        manager._soundtrackLoadCts = loadCts;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            loadCts.Token,
            manager.destroyCancellationToken
        );

        AsyncOperationHandle<SoundtrackSO> playlistLoadHandle = default;
        try
        {
            var sw = Stopwatch.StartNew();
            playlistLoadHandle = manager._playlistLoadHandle =
                Addressables.LoadAssetAsync<SoundtrackSO>(boardSoundtrack.SoundtrackPath);
            await playlistLoadHandle.Task;
            linkedCts.Token.ThrowIfCancellationRequested();

            if (SoundManager._quitting || manager == null || !IsCurrentSession(state, session))
            {
                if (
                    manager != null
                    && playlistLoadHandle.IsValid()
                    && manager._playlistLoadHandle.Equals(playlistLoadHandle)
                )
                    manager.ReleasePlaylistHandle();
                else if (playlistLoadHandle.IsValid())
                    Addressables.Release(playlistLoadHandle);
                return;
            }

            if (
                playlistLoadHandle.Status != AsyncOperationStatus.Succeeded
                || playlistLoadHandle.Result == null
            )
            {
                AppLogger.LogError(
                    "Failed to load SoundTrackSO at path " + boardSoundtrack.SoundtrackPath + ".",
                    preciseTime: true
                );
                manager.ReleasePlaylistHandle();
                return;
            }

            manager.PlayingSoundTrackSO = playlistLoadHandle.Result;
            if (
                manager.PlayingSoundTrackSO.MusicTracks == null
                || manager.PlayingSoundTrackSO.MusicTracks.Length == 0
            )
            {
                AppLogger.LogError("null or empty PlayingSoundTrackSO.", preciseTime: true);
                manager.PlayingSoundTrackSO = null;
                manager.ReleasePlaylistHandle();
                return;
            }

            manager.TrackIndex = 0u;
            var initialMeta = manager.PlayingSoundTrackSO.TrackBankName(0u, isAssetBank: false);
            var initialAsset = manager.PlayingSoundTrackSO.TrackBankName(0u, isAssetBank: true);

            var loaded = await manager.LoadBankAsync(
                FModBank.EBankType.Music,
                initialMeta,
                initialAsset
            );
            if (!loaded)
                return;

            if (
                linkedCts.IsCancellationRequested
                || SoundManager._quitting
                || manager == null
                || manager.PlayingSoundTrackSO == null
                || !IsCurrentSession(state, session)
            )
            {
                UnloadMusicPairIfUnused(manager, initialMeta, initialAsset);
                linkedCts.Token.ThrowIfCancellationRequested();
                return;
            }

            sw.Stop();
            BppLog.InfoEvent(
                MusicTrackLoadedEvent,
                ("stage", "initial"),
                ("soundtrack", manager.PlayingSoundTrackSO.name),
                ("track_index", 0),
                ("track_count", manager.PlayingSoundTrackSO.MusicTracks.Length),
                ("metadata_bank", initialMeta),
                ("asset_bank", initialAsset),
                ("elapsed_ms", sw.ElapsedMilliseconds),
                ("resident_music_banks", CountResidentMusicBanks(manager)),
                ("resident_banks", manager.Banks.Count)
            );

            // PlayTrack triggers our PlayTrack postfix, which maintains the 2-track sliding window
            // (unloads any inactive music banks and preloads only the single next track).
            manager.PlayTrack(0u);
        }
        catch (OperationCanceledException)
        {
            if (
                manager != null
                && playlistLoadHandle.IsValid()
                && manager._playlistLoadHandle.Equals(playlistLoadHandle)
            )
                manager.ReleasePlaylistHandle();
        }
        catch (Exception ex)
        {
            AppLogger.LogException(ex);
            if (
                manager != null
                && playlistLoadHandle.IsValid()
                && manager._playlistLoadHandle.Equals(playlistLoadHandle)
            )
            {
                manager.PlayingSoundTrackSO = null;
                manager.ReleasePlaylistHandle();
            }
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
        if (!IsCurrentWindow(state, session, windowGen))
            yield break;

        if (
            !ReferenceEquals(manager.PlayingSoundTrackSO, expectedSoundtrack)
            || (int)manager.TrackIndex != expectedTrackIndex
        )
            yield break;

        var tracks = ExtractTrackPairs(expectedSoundtrack);
        var loaded = SnapshotLoadedBanks(manager);
        var protectedBanks = CollectManagerProtectedBanks(manager);
        var plan = PlanMusicWindow(tracks, expectedTrackIndex, loaded, protectedBanks);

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

        if (plan.NextTrackToPreload.HasValue && plan.NextTrackIndex.HasValue)
        {
            _ = PreloadNextTrackAsync(
                manager,
                expectedSoundtrack,
                plan.NextTrackIndex.Value,
                plan.NextTrackToPreload.Value,
                session,
                windowGen
            );
        }
    }

    private static async Task PreloadNextTrackAsync(
        SoundManager manager,
        SoundtrackSO expectedSoundtrack,
        int nextTrackIndex,
        BankPair nextPair,
        int session,
        int windowGen
    )
    {
        var state = ManagerStates.GetOrCreateValue(manager);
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

            if (
                manager == null
                || SoundManager._quitting
                || !IsCurrentWindow(state, session, windowGen)
                || !ReferenceEquals(manager.PlayingSoundTrackSO, expectedSoundtrack)
            )
                return;

            var sw = Stopwatch.StartNew();
            var loaded = await manager.LoadBankAsync(
                FModBank.EBankType.Music,
                nextPair.MetadataBank,
                nextPair.AssetBank
            );
            if (!loaded)
                return;

            sw.Stop();

            if (
                manager == null
                || SoundManager._quitting
                || !IsCurrentWindow(state, session, windowGen)
                || !ReferenceEquals(manager.PlayingSoundTrackSO, expectedSoundtrack)
            )
            {
                UnloadMusicPairIfOutsideCurrentWindow(manager, nextPair);
                return;
            }

            BppLog.InfoEvent(
                MusicTrackLoadedEvent,
                ("stage", "preload_next"),
                ("soundtrack", expectedSoundtrack.name),
                ("track_index", nextTrackIndex),
                ("metadata_bank", nextPair.MetadataBank),
                ("asset_bank", nextPair.AssetBank),
                ("elapsed_ms", sw.ElapsedMilliseconds),
                ("resident_music_banks", CountResidentMusicBanks(manager)),
                ("resident_banks", manager.Banks.Count)
            );
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            AppLogger.LogException(ex);
        }
    }

    private static async Task LoadTutorialVoCoreAsync(
        SoundManager manager,
        string meta,
        string asset,
        int generation
    )
    {
        var state = ManagerStates.GetOrCreateValue(manager);
        var sw = Stopwatch.StartNew();
        try
        {
            var loaded = await manager.LoadBankAsync(FModBank.EBankType.SFX, meta, asset);
            sw.Stop();
            if (!loaded || manager == null || SoundManager._quitting)
                return;

            bool stillClaimed;
            lock (state.Sync)
                stillClaimed = state.TutorialVoClaimed && state.TutorialVoGeneration == generation;

            if (!stillClaimed)
            {
                var protectedBanks = CollectManagerProtectedBanks(manager);
                if (
                    !IsProtectedBank(meta, protectedBanks)
                    && !IsProtectedBank(asset, protectedBanks)
                    && manager.IsBankLoaded(meta, isMetadata: false)
                    && manager.IsBankLoaded(asset, isMetadata: false)
                )
                {
                    manager.UnloadBank(meta, asset);
                }
                return;
            }

            BppLog.InfoEvent(
                AsyncBankLoadEvent,
                ("source", "tutorial_vo"),
                ("metadata_bank", meta),
                ("asset_bank", asset),
                ("elapsed_ms", sw.ElapsedMilliseconds),
                ("resident_banks", manager.Banks.Count)
            );
        }
        catch (Exception ex)
        {
            AppLogger.LogException(ex);
        }
    }

    private static async Task LoadSoundBankLoaderCoreAsync(
        SoundBankLoader loader,
        SoundManager manager,
        BankPair pair,
        LoaderLease lease
    )
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var loaded = await manager.LoadBankAsync(
                FModBank.EBankType.SFX,
                pair.MetadataBank,
                pair.AssetBank
            );
            sw.Stop();
            if (!loaded || manager == null || SoundManager._quitting)
                return;

            bool unloadImmediately;
            lock (lease.Sync)
            {
                if (lease.Destroyed)
                {
                    unloadImmediately = GetLoaderRefCount(pair) == 0;
                }
                else
                {
                    lease.Loaded = true;
                    unloadImmediately = false;
                }
            }

            if (unloadImmediately)
            {
                var protectedBanks = CollectManagerProtectedBanks(manager);
                if (
                    !IsProtectedBank(pair.MetadataBank, protectedBanks)
                    && !IsProtectedBank(pair.AssetBank, protectedBanks)
                    && manager.IsBankLoaded(pair.MetadataBank, isMetadata: false)
                    && manager.IsBankLoaded(pair.AssetBank, isMetadata: false)
                )
                {
                    manager.UnloadBank(pair.MetadataBank, pair.AssetBank);
                }
                return;
            }

            BppLog.InfoEvent(
                AsyncBankLoadEvent,
                ("source", "sound_bank_loader"),
                ("metadata_bank", pair.MetadataBank),
                ("asset_bank", pair.AssetBank),
                ("elapsed_ms", sw.ElapsedMilliseconds),
                ("resident_banks", manager.Banks.Count)
            );
        }
        catch (Exception ex)
        {
            AppLogger.LogException(ex);
        }
    }

    private static void SweepResidualMusicBanks(SoundManager manager, string reason)
    {
        var protectedBanks = CollectManagerProtectedBanks(manager);
        var loaded = SnapshotLoadedBanks(manager);
        var toUnload = SelectMusicBanksForFullSweep(loaded, protectedBanks);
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

    private static void UnloadMusicPairIfUnused(SoundManager? manager, string meta, string asset)
    {
        if (manager == null || SoundManager._quitting)
            return;

        var protectedBanks = CollectManagerProtectedBanks(manager);
        if (IsProtectedBank(meta, protectedBanks) || IsProtectedBank(asset, protectedBanks))
            return;

        if (
            !SoundManager.SoundtrackUsesBank(manager.PlayingSoundTrackSO, meta)
            && manager.IsBankLoaded(meta, isMetadata: false)
            && manager.IsBankLoaded(asset, isMetadata: false)
        )
        {
            manager.UnloadBank(meta, asset);
        }
    }

    private static void UnloadMusicPairIfOutsideCurrentWindow(SoundManager? manager, BankPair pair)
    {
        if (manager == null || SoundManager._quitting || !pair.IsValid)
            return;

        var protectedBanks = CollectManagerProtectedBanks(manager);
        if (
            IsProtectedBank(pair.MetadataBank, protectedBanks)
            || IsProtectedBank(pair.AssetBank, protectedBanks)
        )
            return;

        var currentSoundtrack = manager.PlayingSoundTrackSO;
        if (currentSoundtrack != null && currentSoundtrack.MusicTracks != null)
        {
            var tracks = ExtractTrackPairs(currentSoundtrack);
            var plan = PlanMusicWindow(
                tracks,
                (int)manager.TrackIndex,
                SnapshotLoadedBanks(manager),
                protectedBanks
            );
            if (
                plan.KeepBanks.Contains(pair.MetadataBank)
                || plan.KeepBanks.Contains(pair.AssetBank)
            )
                return;
        }

        if (
            manager.IsBankLoaded(pair.MetadataBank, isMetadata: false)
            && manager.IsBankLoaded(pair.AssetBank, isMetadata: false)
        )
        {
            manager.UnloadBank(pair.MetadataBank, pair.AssetBank);
        }
    }

    private static List<string> SelectOrphanedMusicBanks(
        Dictionary<string, BankCategory> loadedByName,
        HashSet<string> keep,
        IReadOnlyCollection<string>? additionalProtectedBanks
    )
    {
        var orphans = new List<string>();
        foreach (var entry in loadedByName)
        {
            if (entry.Value != BankCategory.Music)
                continue;
            if (keep.Contains(entry.Key))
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

    private static bool IsCurrentSession(ManagerAudioState state, int session)
    {
        lock (state.Sync)
            return state.SoundtrackSession == session;
    }

    private static bool IsCurrentWindow(ManagerAudioState state, int session, int windowGen)
    {
        lock (state.Sync)
            return state.SoundtrackSession == session && state.WindowGeneration == windowGen;
    }

    private static void IncrementLoaderRef(BankPair pair)
    {
        lock (LoaderRefLock)
        {
            ActiveLoaderRefs.TryGetValue(pair, out var count);
            ActiveLoaderRefs[pair] = count + 1;
        }
    }

    private static int DecrementLoaderRef(BankPair pair)
    {
        lock (LoaderRefLock)
        {
            if (!ActiveLoaderRefs.TryGetValue(pair, out var count) || count <= 1)
            {
                ActiveLoaderRefs.Remove(pair);
                return 0;
            }
            ActiveLoaderRefs[pair] = count - 1;
            return count - 1;
        }
    }

    private static int GetLoaderRefCount(BankPair pair)
    {
        lock (LoaderRefLock)
            return ActiveLoaderRefs.TryGetValue(pair, out var count) ? count : 0;
    }
}
