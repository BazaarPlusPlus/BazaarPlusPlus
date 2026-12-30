#nullable enable
using System.Diagnostics;
using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Core.Audio;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2Cpp;
using Il2CppAssets.Scripts.Audio;
using Il2CppFMOD.Studio;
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
    private readonly struct ManagerBankKey(nint managerPointer, string bankName)
        : IEquatable<ManagerBankKey>
    {
        public nint ManagerPointer { get; } = managerPointer;
        public string BankName { get; } = bankName;

        public bool Equals(ManagerBankKey other) =>
            ManagerPointer == other.ManagerPointer
            && string.Equals(BankName, other.BankName, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is ManagerBankKey other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(ManagerPointer, StringComparer.Ordinal.GetHashCode(BankName));
    }

    private struct ExternalBankLease
    {
        public int Count;
        public bool UnloadWhenZero;
    }

    private readonly object _lock = new();
    private readonly Dictionary<ManagerBankKey, ExternalBankLease> _externalProtectedBanks = new();
    private readonly Dictionary<nint, long> _managerLifecycleSeq = new();
    private nint _activeManagerPtr;
    private nint _deferredManagerPtr;
    private long _deferredLoadSeq;
    private AndroidSoundtrackManagerState? _activeState;
    private long _nextSeq;
    private long _resetSeq;
    private long _latestLoadSeq;
    private long _activePlaySeq;

    public long NextSequence()
    {
        lock (_lock)
            return ++_nextSeq;
    }

    public bool TryAcceptLoadSequence(long seq, nint managerPointer, bool deferForCombat)
    {
        lock (_lock)
        {
            if (managerPointer == 0 || seq <= _resetSeq || seq < _latestLoadSeq)
                return false;
            if (
                _managerLifecycleSeq.TryGetValue(managerPointer, out var managerSeq)
                && seq < managerSeq
            )
                return false;
            _latestLoadSeq = seq;
            _managerLifecycleSeq[managerPointer] = seq;
            if (deferForCombat)
            {
                _deferredManagerPtr = managerPointer;
                _deferredLoadSeq = seq;
            }
            else
            {
                _deferredManagerPtr = 0;
                _deferredLoadSeq = 0;
                if (managerPointer == _activeManagerPtr && seq > _activePlaySeq)
                    _activePlaySeq = seq;
            }
            return true;
        }
    }

    public bool IsDeferredLoadCurrent(nint managerPointer, long seq)
    {
        lock (_lock)
            return managerPointer != 0
                && seq > 0
                && _deferredManagerPtr == managerPointer
                && _deferredLoadSeq == seq;
    }

    public bool TryConsumeDeferredLoad(nint managerPointer, long seq)
    {
        lock (_lock)
        {
            if (
                managerPointer == 0
                || seq <= 0
                || _deferredManagerPtr != managerPointer
                || _deferredLoadSeq != seq
            )
                return false;
            _deferredManagerPtr = 0;
            _deferredLoadSeq = 0;
            if (managerPointer == _activeManagerPtr && seq > _activePlaySeq)
                _activePlaySeq = seq;
            return true;
        }
    }

    public void ClearDeferredLoad(nint managerPointer, long seq)
    {
        lock (_lock)
        {
            if (_deferredManagerPtr == managerPointer && _deferredLoadSeq == seq)
            {
                _deferredManagerPtr = 0;
                _deferredLoadSeq = 0;
            }
        }
    }

    public bool TryAcceptUnloadOrMenuSequence(long seq, nint managerPointer)
    {
        lock (_lock)
        {
            if (managerPointer == 0 || seq <= _resetSeq)
                return false;
            if (
                _managerLifecycleSeq.TryGetValue(managerPointer, out var managerSeq)
                && seq < managerSeq
            )
                return false;
            _managerLifecycleSeq[managerPointer] = seq;
            var isActive = _activeState != null && _activeManagerPtr == managerPointer;
            var isDeferred = _deferredManagerPtr == managerPointer && _deferredLoadSeq > 0;
            var noOwner = _activeState == null && _deferredManagerPtr == 0;
            if (!isActive && !isDeferred && !noOwner)
                return false;
            if (isDeferred)
            {
                _deferredManagerPtr = 0;
                _deferredLoadSeq = 0;
            }
            if (isActive && seq > _activePlaySeq)
                _activePlaySeq = seq;
            return true;
        }
    }

    public bool TryAdvancePlaySequence(long seq, nint managerPointer)
    {
        lock (_lock)
        {
            if (managerPointer == 0 || seq <= _resetSeq)
                return false;
            var isActive = _activeState != null && _activeManagerPtr == managerPointer;
            var canAdopt = _activeState == null && _deferredManagerPtr == 0;
            if (!isActive && !canAdopt)
                return false;
            if (
                _managerLifecycleSeq.TryGetValue(managerPointer, out var managerSeq)
                && seq < managerSeq
            )
                return false;
            if (seq < _activePlaySeq)
                return false;
            _activePlaySeq = seq;
            return true;
        }
    }

    public AndroidSoundtrackManagerState BeginStateForManager(
        nint managerPointer,
        object? manager = null,
        Action? releaseHandle = null,
        bool canReleaseReplacedHandleOnCurrentThread = false
    )
    {
        AndroidSoundtrackManagerState? replaced = null;
        AndroidSoundtrackManagerState current;
        lock (_lock)
        {
            if (_activeState != null && _activeManagerPtr == managerPointer)
            {
                _activeState.AttachManager(manager, releaseHandle);
                return _activeState;
            }

            replaced = _activeState;
            current = new AndroidSoundtrackManagerState(manager, releaseHandle);
            _activeManagerPtr = managerPointer;
            _activeState = current;
            _activePlaySeq = _managerLifecycleSeq.TryGetValue(managerPointer, out var managerSeq)
                ? managerSeq
                : 0;
        }
        if (replaced != null)
            RetireState(replaced, canReleaseReplacedHandleOnCurrentThread);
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
        object? manager = null,
        Action? releaseHandle = null
    )
    {
        lock (_lock)
        {
            if (_activeState != null)
            {
                if (_activeManagerPtr != managerPointer)
                    return null;
                _activeState.AttachManager(manager, releaseHandle);
                return _activeState;
            }

            var created = new AndroidSoundtrackManagerState(manager, releaseHandle);
            _activeManagerPtr = managerPointer;
            _activeState = created;
            return created;
        }
    }

    public bool IsActiveEntry(AndroidSoundtrackManagerState entry)
    {
        lock (_lock)
            return ReferenceEquals(_activeState, entry);
    }

    // Only the currently active entry may claim a playlist handle release, preventing a replaced
    // M1 entry's stale cancellation continuation from releasing a re-created M1 entry's handle.
    public bool TryClaimActivePlaylistHandleRelease(
        AndroidSoundtrackManagerState entry,
        int session
    )
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_activeState, entry))
                return false;
            return entry.Ownership.TryClaimPlaylistHandleRelease(session);
        }
    }

    public bool TryClaimActiveAnyPlaylistHandleRelease(AndroidSoundtrackManagerState entry)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_activeState, entry))
                return false;
            return entry.Ownership.TryClaimAnyPlaylistHandleRelease();
        }
    }

    public void ProtectExternalMusicBankPair(
        nint managerPointer,
        string? metadataBank,
        string? assetBank
    )
    {
        if (managerPointer == 0)
            return;
        lock (_lock)
        {
            IncrementExternalLocked(managerPointer, metadataBank);
            if (!string.Equals(assetBank, metadataBank, StringComparison.Ordinal))
                IncrementExternalLocked(managerPointer, assetBank);
        }
    }

    public bool ReleaseExternalMusicBankPair(
        nint managerPointer,
        string? metadataBank,
        string? assetBank,
        bool unloadIfUnused = false
    )
    {
        if (managerPointer == 0)
            return false;
        lock (_lock)
        {
            var unloadMeta = DecrementExternalLocked(managerPointer, metadataBank, unloadIfUnused);
            var unloadAsset = string.Equals(assetBank, metadataBank, StringComparison.Ordinal)
                ? unloadMeta
                : DecrementExternalLocked(managerPointer, assetBank, unloadIfUnused);
            return unloadMeta && unloadAsset;
        }
    }

    public HashSet<string> SnapshotExternalProtectedMusicBanks(nint managerPointer)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (managerPointer == 0)
            return result;
        lock (_lock)
        {
            foreach (var key in _externalProtectedBanks.Keys)
            {
                if (key.ManagerPointer == managerPointer)
                    result.Add(key.BankName);
            }
        }
        return result;
    }

    public bool IsExternalBankProtected(nint managerPointer, string? bankName)
    {
        if (managerPointer == 0 || string.IsNullOrEmpty(bankName))
            return false;
        lock (_lock)
            return _externalProtectedBanks.ContainsKey(
                new ManagerBankKey(managerPointer, bankName!)
            );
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
            _deferredManagerPtr = 0;
            _deferredLoadSeq = 0;
            _externalProtectedBanks.Clear();
            _managerLifecycleSeq.Clear();
            _resetSeq = ++_nextSeq;
            _latestLoadSeq = _resetSeq;
            _activePlaySeq = _resetSeq;
        }
        if (previous != null)
            RetireState(previous, canReleaseHandleOnCurrentThread);
    }

    private static void RetireState(
        AndroidSoundtrackManagerState state,
        bool canReleaseHandleOnCurrentThread
    )
    {
        state.CancelSessionCts();
        state.Ownership.InvalidateSoundtrackSession();
        if (canReleaseHandleOnCurrentThread && state.Ownership.TryClaimAnyPlaylistHandleRelease())
            state.TryInvokeReleaseHandle();
        else
            state.Ownership.MarkPlaylistHandleRelinquished();
        state.DetachManager();
    }

    private void IncrementExternalLocked(nint managerPointer, string? bankName)
    {
        if (managerPointer == 0 || string.IsNullOrEmpty(bankName))
            return;
        var key = new ManagerBankKey(managerPointer, bankName!);
        _externalProtectedBanks.TryGetValue(key, out var lease);
        lease.Count++;
        _externalProtectedBanks[key] = lease;
    }

    private bool DecrementExternalLocked(nint managerPointer, string? bankName, bool unloadIfUnused)
    {
        if (managerPointer == 0 || string.IsNullOrEmpty(bankName))
            return false;
        var key = new ManagerBankKey(managerPointer, bankName!);
        if (!_externalProtectedBanks.TryGetValue(key, out var lease))
            return unloadIfUnused;
        lease.UnloadWhenZero |= unloadIfUnused;
        if (lease.Count <= 1)
        {
            _externalProtectedBanks.Remove(key);
            return lease.UnloadWhenZero;
        }
        lease.Count--;
        _externalProtectedBanks[key] = lease;
        return false;
    }
}

internal sealed class AndroidSoundtrackManagerState
{
    private readonly object _sync = new();
    private object? _managerRef;
    private Action? _releaseHandle;
    private CancellationTokenSource? _sessionCts;
    private CancellationToken _sessionToken = CancellationToken.None;

    public AndroidSoundtrackManagerState(object? manager = null, Action? releaseHandle = null)
    {
        _managerRef = manager;
        _releaseHandle = releaseHandle;
    }

    public MusicBankOwnershipState Ownership { get; } = new();

    public void AttachManager(object? manager, Action? releaseHandle)
    {
        lock (_sync)
        {
            if (manager != null)
                _managerRef = manager;
            if (releaseHandle != null)
                _releaseHandle = releaseHandle;
        }
    }

    public void DetachManager()
    {
        lock (_sync)
        {
            _managerRef = null;
            _releaseHandle = null;
        }
    }

    public void TryInvokeReleaseHandle()
    {
        Action? release;
        lock (_sync)
            release = _releaseHandle;
        release?.Invoke();
    }

    public CancellationToken CurrentSessionToken
    {
        get
        {
            lock (_sync)
                return _sessionToken;
        }
    }

    public CancellationToken BeginSessionCts()
    {
        CancellationTokenSource? previous;
        CancellationToken token;
        lock (_sync)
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
        lock (_sync)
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
    private static int _internalUnloadDepth;

    private static void RunInternalUnload(SoundManager manager)
    {
        _internalUnloadDepth++;
        try
        {
            manager.UnloadSoundTrack();
        }
        finally
        {
            _internalUnloadDepth--;
        }
    }

    internal static void StartLoadSoundtrack(SoundManager? manager, SoundtrackSO? boardSoundtrack)
    {
        var seq = Registry.NextSequence();
        if (!AndroidMainThread.Host.IsCurrentThread)
        {
            AndroidMainThread.Host.Post(
                _ => StartLoadSoundtrackOnMain(manager, boardSoundtrack, seq),
                null
            );
            return;
        }
        StartLoadSoundtrackOnMain(manager, boardSoundtrack, seq);
    }

    internal static void OnSoundtrackTrackPlayed(SoundManager? manager, uint trackIndex)
    {
        var seq = Registry.NextSequence();
        if (!AndroidMainThread.Host.IsCurrentThread)
        {
            AndroidMainThread.Host.Post(
                _ => OnSoundtrackTrackPlayedOnMain(manager, trackIndex, seq),
                null
            );
            return;
        }
        OnSoundtrackTrackPlayedOnMain(manager, trackIndex, seq);
    }

    internal static void OnSoundtrackUnloaded(SoundManager? manager)
    {
        if (AndroidMainThread.Host.IsCurrentThread && _internalUnloadDepth > 0)
        {
            HandleSoundtrackUnloadedCore(manager);
            return;
        }
        var seq = Registry.NextSequence();
        if (!AndroidMainThread.Host.IsCurrentThread)
        {
            AndroidMainThread.Host.Post(_ => OnSoundtrackUnloadedOnMain(manager, seq), null);
            return;
        }
        OnSoundtrackUnloadedOnMain(manager, seq);
    }

    internal static void OnMenuAudioStarted(SoundMenuHandler? handler)
    {
        var seq = Registry.NextSequence();
        if (!AndroidMainThread.Host.IsCurrentThread)
        {
            AndroidMainThread.Host.Post(_ => OnMenuAudioStartedOnMain(handler, seq), null);
            return;
        }
        OnMenuAudioStartedOnMain(handler, seq);
    }

    private static void StartLoadSoundtrackOnMain(
        SoundManager? manager,
        SoundtrackSO? boardSoundtrack,
        long seq
    )
    {
        if (!AndroidSoundtrackPatchGate.IsActive || !IsAlive(manager))
            return;

        if (!IsAlive(boardSoundtrack))
        {
            BppLog.WarnEvent(SoundtrackLoadFailedEvent, ("reason", "null_board_soundtrack"));
            return;
        }

        var deferForCombat = IsCombatAudioActive(manager!);
        if (!Registry.TryAcceptLoadSequence(seq, manager!.Pointer, deferForCombat))
            return;

        using (AndroidMainThread.Host.Enter())
        {
            if (deferForCombat)
                _ = DeferLoadUntilCombatEndsAsync(manager, manager.Pointer, boardSoundtrack!, seq);
            else
                _ = LoadSoundtrackWindowedAsync(manager, boardSoundtrack!);
        }
    }

    private static async Task DeferLoadUntilCombatEndsAsync(
        SoundManager manager,
        nint managerPointer,
        SoundtrackSO boardSoundtrack,
        long seq
    )
    {
        try
        {
            while (true)
            {
                await AndroidMainThread.Host.WhenAsync(
                    () =>
                        !AndroidSoundtrackPatchGate.IsActive
                        || !Registry.IsDeferredLoadCurrent(managerPointer, seq)
                        || !IsAlive(manager)
                        || !IsAlive(boardSoundtrack)
                        || SoundManager._quitting
                        || AndroidLobbyScene.IsActive()
                        || IsSavedSingleBattleReplay()
                        || !IsCombatAudioActive(manager),
                    Timeout.InfiniteTimeSpan
                );

                if (
                    !AndroidSoundtrackPatchGate.IsActive
                    || !Registry.IsDeferredLoadCurrent(managerPointer, seq)
                    || !IsAlive(manager)
                    || !IsAlive(boardSoundtrack)
                    || SoundManager._quitting
                    || AndroidLobbyScene.IsActive()
                    || IsSavedSingleBattleReplay()
                )
                    return;

                if (!IsCombatAudioActive(manager))
                    break;
            }

            if (!Registry.TryConsumeDeferredLoad(managerPointer, seq))
                return;

            await LoadSoundtrackWindowedAsync(manager, boardSoundtrack);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            BppLog.WarnEvent(
                SoundtrackLoadFailedEvent,
                ex,
                ("reason", "deferred_combat_load_failed")
            );
        }
        finally
        {
            Registry.ClearDeferredLoad(managerPointer, seq);
        }
    }

    private static void OnSoundtrackTrackPlayedOnMain(
        SoundManager? manager,
        uint trackIndex,
        long seq
    )
    {
        if (!AndroidSoundtrackPatchGate.IsActive || !IsAlive(manager) || SoundManager._quitting)
            return;

        if (!Registry.TryAdvancePlaySequence(seq, manager!.Pointer))
            return;

        var soundtrack = manager.PlayingSoundTrackSO;
        if (
            !IsAlive(soundtrack)
            || soundtrack!.MusicTracks == null
            || soundtrack.MusicTracks.Length == 0
        )
            return;

        if (trackIndex >= (uint)soundtrack.MusicTracks.Length || manager.TrackIndex != trackIndex)
            return;

        if (manager.MusicPlayer == null || !manager.MusicPlayer.MusicEvent.isValid())
            return;

        var entry = Registry.TryGetOrAdoptState(
            manager.Pointer,
            manager,
            CreateHandleReleaser(manager)
        );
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

    private static void OnSoundtrackUnloadedOnMain(SoundManager? manager, long seq)
    {
        if (!AndroidSoundtrackPatchGate.IsActive || !IsAlive(manager))
            return;

        if (!Registry.TryAcceptUnloadOrMenuSequence(seq, manager!.Pointer))
            return;

        HandleSoundtrackUnloadedCore(manager);
    }

    private static void HandleSoundtrackUnloadedCore(SoundManager? manager)
    {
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

    private static void OnMenuAudioStartedOnMain(SoundMenuHandler? handler, long seq)
    {
        if (!AndroidSoundtrackPatchGate.IsActive || !IsAlive(handler) || SoundManager._quitting)
            return;

        var manager = handler!._soundManager;
        if (!IsAlive(manager))
            return;

        if (!Registry.TryAcceptUnloadOrMenuSequence(seq, manager!.Pointer))
            return;

        var entry = Registry.TryGetState(manager.Pointer);
        if (entry != null)
        {
            entry.CancelSessionCts();
            entry.Ownership.InvalidateSoundtrackSession();
        }
        manager.CancelSoundtrackLoad();

        if (IsAlive(manager.PlayingSoundTrackSO))
        {
            RunInternalUnload(manager);
            return;
        }

        if (entry != null && Registry.TryClaimActiveAnyPlaylistHandleRelease(entry))
            manager.ReleasePlaylistHandle();

        SweepResidualMusicBanks(manager, entry?.Ownership, "main_menu");
    }

    internal static void ProtectExternalMusicBankPair(
        nint managerPointer,
        string? metadataBank,
        string? assetBank
    ) => Registry.ProtectExternalMusicBankPair(managerPointer, metadataBank, assetBank);

    internal static HashSet<string> SnapshotExternalProtectedMusicBanks(SoundManager? manager) =>
        IsAlive(manager)
            ? Registry.SnapshotExternalProtectedMusicBanks(manager!.Pointer)
            : new HashSet<string>(StringComparer.Ordinal);

    internal static bool IsBankProtectedOrActiveSoundtrack(
        SoundManager? manager,
        nint managerPointer,
        string? metadataBank,
        string? assetBank
    )
    {
        if (
            Registry.IsExternalBankProtected(managerPointer, metadataBank)
            || Registry.IsExternalBankProtected(managerPointer, assetBank)
        )
            return true;
        if (!IsAlive(manager))
            return false;
        var pending = Registry.SnapshotPendingMusicBanks(manager!.Pointer);
        if (
            (!string.IsNullOrEmpty(metadataBank) && pending.Contains(metadataBank!))
            || (!string.IsNullOrEmpty(assetBank) && pending.Contains(assetBank!))
        )
            return true;
        var soundtrack = manager.PlayingSoundTrackSO;
        if (!IsAlive(soundtrack))
            return false;
        var keep = SoundtrackWindowPolicy.BuildMusicKeepSet(
            ExtractTrackPairs(soundtrack!),
            (int)manager.TrackIndex,
            Registry.TryGetState(manager.Pointer)?.Ownership.GetPreloadedTrackPair()
        );
        return (!string.IsNullOrEmpty(metadataBank) && keep.Contains(metadataBank!))
            || (!string.IsNullOrEmpty(assetBank) && keep.Contains(assetBank!));
    }

    internal static void ReleaseExternalMusicLease(
        SoundManager? manager,
        nint managerPointer,
        string? metadataBank,
        string? assetBank,
        bool unloadIfUnused
    )
    {
        var shouldUnload = Registry.ReleaseExternalMusicBankPair(
            managerPointer,
            metadataBank,
            assetBank,
            unloadIfUnused
        );
        if (
            !shouldUnload
            || !IsAlive(manager)
            || manager!.Pointer != managerPointer
            || SoundManager._quitting
            || string.IsNullOrEmpty(metadataBank)
            || string.IsNullOrEmpty(assetBank)
            || IsBankProtectedOrActiveSoundtrack(manager, managerPointer, metadataBank, assetBank)
        )
            return;
        if (manager.IsBankLoaded(metadataBank!, false) && manager.IsBankLoaded(assetBank!, false))
            manager.UnloadBank(metadataBank!, assetBank!);
    }

    internal static HashSet<string> SnapshotPendingMusicBanks(SoundManager? manager)
    {
        if (!IsAlive(manager))
            return new HashSet<string>(StringComparer.Ordinal);
        return Registry.SnapshotPendingMusicBanks(manager!.Pointer);
    }

    internal static void Reset() => Registry.Reset(AndroidMainThread.Host.IsCurrentThread);

    private static Action CreateHandleReleaser(SoundManager manager) =>
        () =>
        {
            if (IsAlive(manager))
            {
                try
                {
                    manager.ReleasePlaylistHandle();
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

    private static async Task LoadSoundtrackWindowedAsync(
        SoundManager manager,
        SoundtrackSO boardSoundtrack
    )
    {
        AndroidSoundtrackManagerState? entry = null;
        var session = 0;
        try
        {
            RunInternalUnload(manager);
            if (!IsAlive(manager) || SoundManager._quitting)
                return;

            entry = Registry.BeginStateForManager(
                manager.Pointer,
                manager,
                CreateHandleReleaser(manager),
                canReleaseReplacedHandleOnCurrentThread: AndroidMainThread.Host.IsCurrentThread
            );
            session = entry.Ownership.BeginSoundtrackSession();
            var token = entry.BeginSessionCts();

            var started = await SoundtrackWindowPolicy.RunSoundtrackLoadAsync(
                entry.Ownership,
                session,
                token,
                new PlaylistAdapter(manager, entry, boardSoundtrack, session, token)
            );
            if (
                !started
                && IsAlive(manager)
                && Registry.IsActiveEntry(entry)
                && entry.Ownership.IsCurrentSession(session)
            )
            {
                manager.PlayingSoundTrackSO = null;
                if (Registry.TryClaimActivePlaylistHandleRelease(entry, session))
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
                && Registry.TryClaimActivePlaylistHandleRelease(entry, session)
            )
                manager.ReleasePlaylistHandle();
        }
        catch (Exception ex)
        {
            BppLog.WarnEvent(SoundtrackLoadFailedEvent, ex, ("reason", "load_exception"));
            if (
                entry != null
                && IsAlive(manager)
                && Registry.IsActiveEntry(entry)
                && entry.Ownership.IsCurrentSession(session)
            )
            {
                manager.PlayingSoundTrackSO = null;
                if (Registry.TryClaimActivePlaylistHandleRelease(entry, session))
                    manager.ReleasePlaylistHandle();
                if (!SoundManager._quitting)
                    SweepResidualMusicBanks(manager, entry.Ownership, "load_exception");
            }
            else if (
                entry != null
                && IsAlive(manager)
                && Registry.TryClaimActivePlaylistHandleRelease(entry, session)
            )
            {
                manager.ReleasePlaylistHandle();
            }
        }
    }

    private static async Task ResumeInitialTrackAfterCombatAsync(
        SoundManager manager,
        AndroidSoundtrackManagerState entry,
        SoundtrackSO expectedSoundtrack,
        int session,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await AndroidMainThread.Host.WhenAsync(
                () =>
                    !AndroidSoundtrackPatchGate.IsActive
                    || !IsAlive(manager)
                    || SoundManager._quitting
                    || !Registry.IsActiveEntry(entry)
                    || !entry.Ownership.IsCurrentSession(session)
                    || !SameNative(manager.PlayingSoundTrackSO, expectedSoundtrack)
                    || AndroidLobbyScene.IsActive()
                    || IsSavedSingleBattleReplay()
                    || !IsCombatAudioActive(manager),
                Timeout.InfiniteTimeSpan,
                cancellationToken
            );

            // Give native BattleMusicStoppedCallback / ReplayMusicSession.EndCombat first chance to resume.
            await AndroidMainThread.Host.FramesAsync(2, cancellationToken);

            if (
                !AndroidSoundtrackPatchGate.IsActive
                || !IsAlive(manager)
                || SoundManager._quitting
                || !Registry.IsActiveEntry(entry)
                || !entry.Ownership.IsCurrentSession(session)
                || !SameNative(manager.PlayingSoundTrackSO, expectedSoundtrack)
                || AndroidLobbyScene.IsActive()
                || IsSavedSingleBattleReplay()
                || IsCombatAudioActive(manager)
            )
                return;

            if (IsAnyMusicPlaying(manager))
                return;

            manager.PlayTrack(0u);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            BppLog.WarnEvent(
                SoundtrackLoadFailedEvent,
                ex,
                ("reason", "post_combat_resume_failed")
            );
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

            if (!IsAlive(manager) || SoundManager._quitting || !Registry.IsActiveEntry(entry))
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
                || !Registry.IsActiveEntry(entry)
                || !entry.Ownership.IsCurrentWindow(session, windowGen)
                || clock.Elapsed >= NextTrackPreloadDelay,
            Timeout.InfiniteTimeSpan,
            cancellationToken
        );

        if (
            !IsAlive(manager)
            || SoundManager._quitting
            || !Registry.IsActiveEntry(entry)
            || !entry.Ownership.IsCurrentWindow(session, windowGen)
        )
            return;

        await SoundtrackWindowPolicy.PreloadNextTrackWithFallbackAsync(
            entry.Ownership,
            session,
            windowGen,
            candidates,
            new PreloadAdapter(manager, entry, expectedSoundtrack)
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

        var activeOwnership = Registry.TryGetState(manager.Pointer)?.Ownership;
        var protectedBanks = CollectManagerProtectedBanks(manager);
        var loaded = SnapshotLoadedBanks(manager);
        var pending = CollectReconcilePendingBanks(ownership, activeOwnership);
        var soundtrack = manager.PlayingSoundTrackSO;
        var keepBanks = SoundtrackWindowPolicy.BuildMusicKeepSet(
            IsAlive(soundtrack) ? ExtractTrackPairs(soundtrack!) : null,
            (int)manager.TrackIndex,
            (activeOwnership ?? ownership).GetPreloadedTrackPair()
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

    internal static HashSet<string> CollectReconcilePendingBanks(
        MusicBankOwnershipState callerOwnership,
        MusicBankOwnershipState? activeOwnership
    )
    {
        var pending = callerOwnership.SnapshotPendingMusicBanks();
        if (activeOwnership != null && !ReferenceEquals(activeOwnership, callerOwnership))
        {
            foreach (var bank in activeOwnership.SnapshotPendingMusicBanks())
                pending.Add(bank);
        }
        return pending;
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
        foreach (var name in Registry.SnapshotExternalProtectedMusicBanks(manager.Pointer))
            protectedBanks.Add(name);
        return protectedBanks;
    }

    private static bool IsSavedSingleBattleReplay() =>
        !BazaarPlusPlus.Game.FullRunReplay.FullRunReplayGuard.IsActive
        && AppState.CurrentState?.TryCast<ReplayState>() != null;

    private static bool IsCombatAudioActive(SoundManager manager)
    {
        if (Data.IsInCombat || AndroidReplayMusic.Session.InCombat)
            return true;
        var player = manager.MusicPlayer;
        return player != null && player.MusicEvent.isValid() && player.IsCombatMusic();
    }

    private static bool IsAnyMusicPlaying(SoundManager manager)
    {
        var player = manager.MusicPlayer;
        if (player == null || !player.MusicEvent.isValid())
            return false;
        return player.MusicEvent.getPlaybackState(out var state) == Il2CppFMOD.RESULT.OK
            && state is not (PLAYBACK_STATE.STOPPED or PLAYBACK_STATE.STOPPING);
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
        AndroidSoundtrackManagerState managerState
    ) : ISoundtrackAudioAdapter
    {
        protected SoundManager Manager { get; } = soundManager;
        protected AndroidSoundtrackManagerState State { get; } = managerState;
        protected MusicBankOwnershipState Ownership => State.Ownership;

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
        AndroidSoundtrackManagerState state,
        SoundtrackSO boardSoundtrack,
        int session,
        CancellationToken sessionToken
    ) : AudioAdapter(manager, state), ISoundtrackPlaylistAdapter<SoundtrackSO>
    {
        public async Task<SoundtrackSO?> LoadPlaylistAsync(
            int loadSession,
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
            Ownership.RegisterPlaylistHandle(loadSession);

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
            if (IsAlive(Manager) && Registry.IsActiveEntry(State))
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
            if (SoundManager._quitting || !IsAlive(Manager) || !Registry.IsActiveEntry(State))
                return;

            var singleBattleReplay = IsSavedSingleBattleReplay();
            var combatActive = IsCombatAudioActive(Manager);
            BppLog.InfoEvent(
                MusicTrackLoadedEvent,
                (
                    "stage",
                    singleBattleReplay ? "initial_suppressed_single_replay"
                    : combatActive ? "initial_deferred_combat"
                    : "initial"
                ),
                ("soundtrack", playlist.name),
                ("track_index", 0),
                ("track_count", playlist.MusicTracks.Length),
                ("metadata_bank", pair.MetadataBank),
                ("asset_bank", pair.AssetBank),
                ("elapsed_ms", elapsedMs),
                ("resident_music_banks", CountResidentMusicBanks(Manager)),
                ("resident_banks", Manager.Banks?.Count ?? 0)
            );

            if (singleBattleReplay)
                return;

            if (combatActive)
                _ = ResumeInitialTrackAfterCombatAsync(
                    Manager,
                    State,
                    playlist,
                    session,
                    sessionToken
                );
            else
                Manager.PlayTrack(0u);
        }
    }

    private sealed class PreloadAdapter(
        SoundManager manager,
        AndroidSoundtrackManagerState state,
        SoundtrackSO expectedSoundtrack
    ) : AudioAdapter(manager, state), ISoundtrackPreloadAdapter
    {
        public bool IsWindowStillValid() =>
            IsAlive(Manager)
            && !SoundManager._quitting
            && Registry.IsActiveEntry(State)
            && SameNative(Manager.PlayingSoundTrackSO, expectedSoundtrack);

        public void LogException(Exception exception) =>
            BppLog.WarnEvent(SoundtrackLoadFailedEvent, exception, ("reason", "preload_exception"));

        public void OnPreloaded(PreloadCandidate candidate, long elapsedMs)
        {
            if (!IsAlive(Manager) || SoundManager._quitting || !Registry.IsActiveEntry(State))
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
