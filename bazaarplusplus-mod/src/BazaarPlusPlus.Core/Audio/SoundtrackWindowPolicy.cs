using System.Diagnostics;

namespace BazaarPlusPlus.Core.Audio;

public enum BankCategory
{
    Master,
    Music,
    Sfx,
    Vo,
}

public readonly record struct BankPair(string MetadataBank, string AssetBank)
{
    public bool IsValid => !string.IsNullOrEmpty(MetadataBank) && !string.IsNullOrEmpty(AssetBank);
}

public readonly record struct LoadedBankSnapshot(string BankName, BankCategory Category);

public readonly record struct PreloadCandidate(int TrackIndex, BankPair Pair);

public sealed record MusicWindowPlan(
    int? NextTrackIndex,
    IReadOnlyList<BankPair> InactiveTrackPairsToUnload,
    IReadOnlyList<string> OrphanedMusicBanksToUnload
);

public interface ISoundtrackAudioAdapter
{
    Task<bool> LoadBankPairAsync(BankPair pair);
    void ReconcileMusicPair(BankPair pair);
}

public interface ISoundtrackPlaylistAdapter<TPlaylist> : ISoundtrackAudioAdapter
    where TPlaylist : class
{
    Task<TPlaylist?> LoadPlaylistAsync(int session, CancellationToken cancellationToken);
    void ReleasePlaylistHandle();
    BankPair? GetInitialTrackPair(TPlaylist playlist);
    void ActivatePlaylist(TPlaylist playlist);
    void PlayInitialTrack(TPlaylist playlist, BankPair pair, long elapsedMs);
}

public interface ISoundtrackPreloadAdapter : ISoundtrackAudioAdapter
{
    bool IsWindowStillValid();
    void OnPreloaded(PreloadCandidate candidate, long elapsedMs);
    void LogException(Exception exception);
}

/// <summary>
/// Tracks soundtrack session/window ownership and per-bank pending music load refcounts for a
/// single <c>SoundManager</c> instance.
/// </summary>
public sealed class MusicBankOwnershipState
{
    private readonly object _sync = new();
    private readonly Dictionary<string, int> _pendingMusicBankRefs = new(StringComparer.Ordinal);
    private int _soundtrackSession;
    private int _windowGeneration;
    private int? _playlistHandleOwnerSession;
    private BankPair? _preloadedTrackPair;

    public int BeginSoundtrackSession()
    {
        lock (_sync)
        {
            _preloadedTrackPair = null;
            _windowGeneration++;
            return ++_soundtrackSession;
        }
    }

    public void InvalidateSoundtrackSession()
    {
        lock (_sync)
        {
            _preloadedTrackPair = null;
            _soundtrackSession++;
            _windowGeneration++;
        }
    }

    public void RegisterPlaylistHandle(int session)
    {
        lock (_sync)
        {
            if (_soundtrackSession == session)
                _playlistHandleOwnerSession = session;
        }
    }

    public void MarkPlaylistHandleRelinquished()
    {
        lock (_sync)
            _playlistHandleOwnerSession = null;
    }

    public bool TryClaimPlaylistHandleRelease(int session)
    {
        lock (_sync)
        {
            if (_playlistHandleOwnerSession != session)
                return false;
            _playlistHandleOwnerSession = null;
            return true;
        }
    }

    public bool TryClaimAnyPlaylistHandleRelease()
    {
        lock (_sync)
        {
            if (!_playlistHandleOwnerSession.HasValue)
                return false;
            _playlistHandleOwnerSession = null;
            return true;
        }
    }

    public (int Session, int WindowGeneration) BeginMusicWindow()
    {
        lock (_sync)
        {
            _preloadedTrackPair = null;
            var windowGen = ++_windowGeneration;
            return (_soundtrackSession, windowGen);
        }
    }

    public bool IsCurrentSession(int session)
    {
        lock (_sync)
            return _soundtrackSession == session;
    }

    public bool IsCurrentWindow(int session, int windowGen)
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

    public BankPair? GetPreloadedTrackPair()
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

    public HashSet<string> SnapshotPendingMusicBanks()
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

public static class SoundtrackWindowPolicy
{
    /// <summary>
    /// Pure state-machine planner for the 2-track sliding music window.
    /// Keeps the active playing track, the immediate next track (or active fallback preloaded pair),
    /// and any in-flight pending music banks protected from sweeps, selects all other loaded
    /// soundtrack track pairs and orphaned <see cref="BankCategory.Music"/> banks for unloading.
    /// </summary>
    public static MusicWindowPlan PlanMusicWindow(
        IReadOnlyList<BankPair>? soundtrackTracks,
        int activeTrackIndex,
        IReadOnlyList<LoadedBankSnapshot>? loadedBanks,
        IReadOnlyCollection<string>? additionalProtectedBanks = null,
        IReadOnlyCollection<string>? pendingMusicBanks = null,
        BankPair? activePreloadedPair = null
    )
    {
        var pending = BuildPendingSet(pendingMusicBanks);
        var loadedByName = IndexLoadedBanks(loadedBanks);
        var excluded = BuildMusicKeepSet(soundtrackTracks, activeTrackIndex, activePreloadedPair);
        var trackCount = soundtrackTracks?.Count ?? 0;
        if (trackCount <= 0 || activeTrackIndex < 0 || activeTrackIndex >= trackCount)
        {
            return new MusicWindowPlan(
                null,
                Array.Empty<BankPair>(),
                SelectOrphanedMusicBanks(loadedByName, excluded, pending, additionalProtectedBanks)
            );
        }

        int? nextTrackIndex = trackCount > 1 ? (activeTrackIndex + 1) % trackCount : null;
        var inactivePairs = new List<BankPair>();
        for (var i = 0; i < trackCount; i++)
        {
            var track = soundtrackTracks![i];
            if (!track.IsValid)
                continue;
            if (excluded.Contains(track.MetadataBank) || excluded.Contains(track.AssetBank))
                continue;
            if (pending.Contains(track.MetadataBank) || pending.Contains(track.AssetBank))
                continue;
            if (
                FmodBankPolicy.IsProtectedBank(track.MetadataBank, additionalProtectedBanks)
                || FmodBankPolicy.IsProtectedBank(track.AssetBank, additionalProtectedBanks)
            )
                continue;
            if (
                !loadedByName.TryGetValue(track.MetadataBank, out var metaType)
                || !loadedByName.TryGetValue(track.AssetBank, out var assetType)
            )
                continue;
            if (metaType != BankCategory.Music || assetType != BankCategory.Music)
                continue;

            // Once scheduled as a pair, neither half is eligible for another pair or the orphan sweep.
            AddPair(excluded, track);
            inactivePairs.Add(track);
        }

        return new MusicWindowPlan(
            nextTrackIndex,
            inactivePairs,
            SelectOrphanedMusicBanks(loadedByName, excluded, pending, additionalProtectedBanks)
        );
    }

    public static HashSet<string> BuildMusicKeepSet(
        IReadOnlyList<BankPair>? tracks,
        int activeIndex,
        BankPair? preloaded
    )
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        if (tracks == null || activeIndex < 0 || activeIndex >= tracks.Count)
            return keep;

        AddPair(keep, tracks[activeIndex]);
        if (tracks.Count > 1)
            AddPair(keep, tracks[(activeIndex + 1) % tracks.Count]);
        if (preloaded.HasValue)
            AddPair(keep, preloaded.Value);
        return keep;
    }

    private static Dictionary<string, BankCategory> IndexLoadedBanks(
        IReadOnlyList<LoadedBankSnapshot>? loadedBanks
    )
    {
        var index = new Dictionary<string, BankCategory>(StringComparer.Ordinal);
        if (loadedBanks != null)
            foreach (var entry in loadedBanks)
                if (!string.IsNullOrEmpty(entry.BankName))
                    index[entry.BankName] = entry.Category;
        return index;
    }

    /// <summary>
    /// Builds a bounded, single-traversal list of distinct unloaded candidate tracks after
    /// <paramref name="activeTrackIndex"/> so next-track preloading can fall forward if the
    /// immediate next track fails to load instead of stalling on the current track indefinitely.
    /// Returns an empty list if the immediate next distinct track is already loaded.
    /// </summary>
    public static IReadOnlyList<PreloadCandidate> BuildPreloadCandidateOrder(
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
    /// when no soundtrack is active (e.g., after <c>UnloadSoundTrack</c> or
    /// on returning to Main Menu), excluding any bank currently in-flight or protected.
    /// </summary>
    public static IReadOnlyList<string> SelectMusicBanksForFullSweep(
        IReadOnlyList<LoadedBankSnapshot>? loadedBanks,
        IReadOnlyCollection<string>? additionalProtectedBanks = null,
        IReadOnlyCollection<string>? pendingMusicBanks = null
    ) =>
        FmodBankPolicy.SelectMusicBanksForFullSweep(
            loadedBanks
                ?.Where(bank => bank.Category == BankCategory.Music)
                .Select(bank => bank.BankName),
            additionalProtectedBanks,
            pendingMusicBanks
        );

    /// <summary>
    /// Reconciles each half of a completed/stale music <paramref name="pair"/> independently
    /// against current ownership (<paramref name="activeKeepBanks"/>), still-pending loads
    /// (<paramref name="pendingMusicBanks"/>), <see cref="BankCategory.Music"/>, and protected
    /// core banks. Prevents half-loaded bank leaks when cancellation or sweep interleaves between
    /// asset and metadata bank registration.
    /// </summary>
    public static IReadOnlyList<string> SelectHalfBanksToUnloadOnReconcile(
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
        var loadedByName = IndexLoadedBanks(loadedBanks);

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
    /// Bounded, single-traversal async next-track preloader for the current window.
    /// On preload failure, falls forward through subsequent distinct tracks while the window stays
    /// valid, tracking pending pairs across sweeps and reconciling stale/failed halves independently.
    /// </summary>
    public static async Task<PreloadCandidate?> PreloadNextTrackWithFallbackAsync(
        MusicBankOwnershipState ownership,
        int session,
        int windowGen,
        IReadOnlyList<PreloadCandidate> candidates,
        ISoundtrackPreloadAdapter audio
    )
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            if (!ownership.IsCurrentWindow(session, windowGen) || !audio.IsWindowStillValid())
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
                loaded = await audio.LoadBankPairAsync(pair);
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
                audio.LogException(ex);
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
                || !audio.IsWindowStillValid()
            )
            {
                audio.ReconcileMusicPair(pair);
                return null;
            }

            if (loaded)
            {
                ownership.SetPreloadedTrackPair(session, windowGen, pair);
                audio.OnPreloaded(candidate, sw.ElapsedMilliseconds);
                return candidate;
            }

            // Failed attempt: reconcile any half that may have registered before failing, then try
            // the next distinct candidate in the bounded traversal.
            audio.ReconcileMusicPair(pair);
        }

        return null;
    }

    /// <summary>
    /// Enforces session/cancellation invalidation
    /// (including menu entry during a pending playlist load) and per-half pending music bank
    /// reconciliation on cancellation or supersession.
    /// </summary>
    public static async Task<bool> RunSoundtrackLoadAsync<TPlaylist>(
        MusicBankOwnershipState ownership,
        int session,
        CancellationToken cancellationToken,
        ISoundtrackPlaylistAdapter<TPlaylist> audio
    )
        where TPlaylist : class
    {
        void ReleaseOwnedPlaylistHandle()
        {
            if (ownership.TryClaimPlaylistHandleRelease(session))
                audio.ReleasePlaylistHandle();
        }

        var sw = Stopwatch.StartNew();
        TPlaylist? playlist;
        try
        {
            playlist = await audio.LoadPlaylistAsync(session, cancellationToken);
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

        var initialPair = audio.GetInitialTrackPair(playlist);
        if (!initialPair.HasValue || !initialPair.Value.IsValid)
        {
            ReleaseOwnedPlaylistHandle();
            return false;
        }

        audio.ActivatePlaylist(playlist);

        var pair = initialPair.Value;
        var loaded = false;
        var cancelled = false;
        Exception? loadError = null;
        ownership.BeginPendingMusicPair(pair);
        try
        {
            loaded = await audio.LoadBankPairAsync(pair);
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
            audio.ReconcileMusicPair(pair);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(loadError).Throw();
        }

        if (
            cancelled
            || cancellationToken.IsCancellationRequested
            || !ownership.IsCurrentSession(session)
        )
        {
            audio.ReconcileMusicPair(pair);
            return false;
        }

        if (!loaded)
        {
            audio.ReconcileMusicPair(pair);
            return false;
        }

        audio.PlayInitialTrack(playlist, pair, sw.ElapsedMilliseconds);
        return true;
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
        if (FmodBankPolicy.IsProtectedBank(bankName, additionalProtectedBanks))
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
            if (FmodBankPolicy.IsProtectedBank(entry.Key, additionalProtectedBanks))
                continue;
            orphans.Add(entry.Key);
        }
        return orphans;
    }

    private static void AddPair(HashSet<string> keep, BankPair pair)
    {
        if (!string.IsNullOrEmpty(pair.MetadataBank))
            keep.Add(pair.MetadataBank);
        if (!string.IsNullOrEmpty(pair.AssetBank))
            keep.Add(pair.AssetBank);
    }
}
